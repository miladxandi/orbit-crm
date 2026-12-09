using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Orbit.Application;
using Orbit.Application.Common;
using Orbit.Application.Dtos;
using Orbit.Domain;
using Orbit.Domain.Crm;
using Orbit.Infrastructure.Fx;

namespace Orbit.Infrastructure.Services;

/// <summary>
/// Workspace configuration: the settings row, the deal pipeline, lead sources and the
/// currency table.
/// </summary>
public class SettingsService(OrbitDbContext db, ICurrentUser currentUser, IMoneyConverter money, IMemoryCache cache,
    FxRateSync fx)
    : ServiceBase(db, currentUser), ISettingsService
{
    // Reads follow the module that consumes the data: sources feed lead pickers, stages
    // and currencies feed deal totals. Writes always need SettingsManage.
    private static readonly Regex CurrencyCodePattern = new("^[A-Za-z]{3}$", RegexOptions.Compiled);

    private sealed record DealRow(Guid StageId, OpportunityStatus Status, decimal Amount, string CurrencyCode);

    public async Task<WorkspaceSettingsDto> GetWorkspaceAsync(CancellationToken ct = default)
    {
        var settings = await WorkspaceAsync(ct);
        return await MapAsync(settings, ct);
    }

    public async Task<WorkspaceSettingsDto> UpdateWorkspaceAsync(UpdateWorkspaceSettingsRequest request,
        CancellationToken ct = default)
    {
        Require(Permissions.SettingsManage);

        var code = NormalizeCode(request.DefaultCurrencyCode);
        var currency = await Db.Currencies.AsNoTracking().FirstOrDefaultAsync(c => c.Code == code, ct)
                       ?? throw new DomainRuleException($"ارز {code} در تنظیمات فضای کاری تعریف نشده است.");
        if (!currency.IsActive)
            throw new DomainRuleException($"ارز {code} غیرفعال است؛ پیش از انتخاب به عنوان ارز پیش‌فرض آن را فعال کنید.");

        var timeZoneId = RequireValue(request.TimeZoneId, "منطقه زمانی");
        try
        {
            TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);
        }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            throw new DomainRuleException($"منطقه زمانی «{timeZoneId}» روی این سرور در دسترس نیست.");
        }

        var weekStartsOn = Math.Clamp(request.WeekStartsOn, 0, 6);
        var reminderMinutes = Math.Clamp(request.ReminderMinutesBeforeCall, 0, 1440);
        var workspaceName = RequireValue(request.WorkspaceName, "نام فضای کاری");
        var revenueTarget = Math.Max(0m, request.MonthlyRevenueTarget);
        var now = DateTime.UtcNow;
        var settings = await WorkspaceAsync(ct);
        var previousDefault = settings.DefaultCurrencyCode;

        var changes = new List<string>();
        Track(changes, "نام فضای کاری", settings.WorkspaceName, workspaceName);
        Track(changes, "منطقه زمانی", settings.TimeZoneId, timeZoneId);
        Track(changes, "ارز پیش‌فرض", settings.DefaultCurrencyCode, code);
        Track(changes, "شروع هفته", settings.WeekStartsOn, weekStartsOn);
        Track(changes, "یادآورهای پیگیری", settings.FollowUpRemindersEnabled, request.FollowUpRemindersEnabled);
        Track(changes, "دقیقه یادآور پیش از تماس", settings.ReminderMinutesBeforeCall, reminderMinutes);
        Track(changes, "هدف درآمد ماهانه", settings.MonthlyRevenueTarget, revenueTarget);

        settings.WorkspaceName = workspaceName;
        settings.TimeZoneId = timeZoneId;
        settings.WeekStartsOn = weekStartsOn;
        settings.FollowUpRemindersEnabled = request.FollowUpRemindersEnabled;
        settings.ReminderMinutesBeforeCall = reminderMinutes;
        settings.MonthlyRevenueTarget = revenueTarget;
        settings.UpdatedAtUtc = now;

        await ApplyDefaultCurrencyAsync(settings, code, ct);

        // The settings row is not change-audited by the interceptor, so the timeline keeps the story.
        Db.Activities.Add(Activity.Create(ActivityType.StatusChange, "تنظیمات فضای کاری بروزرسانی شد", now, ActorId,
            body: changes.Count == 0 ? "مقداری تغییر نکرد." : string.Join(" · ", changes),
            metadata: new { changes }));

        await Db.SaveChangesAsync(ct);
        if (previousDefault != settings.DefaultCurrencyCode) MoneyConverter.InvalidateRates(cache);

        return await MapAsync(settings, ct);
    }

    public async Task<MoneyContextDto> GetMoneyContextAsync(CancellationToken ct = default)
    {
        var settings = await WorkspaceAsync(ct);
        var currencies = await Db.Currencies.AsNoTracking().OrderBy(c => c.SortOrder).ThenBy(c => c.Code)
            .ToListAsync(ct);
        var newest = MoneyConverter.NewestRates(Db);

        // The stamp answers «when did these numbers last move», and a hand-entered rate moves them exactly as
        // much as a fetched one, so both tables are in the max.
        var stamp = currencies.Count > 0
            ? currencies.Max(c => c.UpdatedAtUtc ?? c.CreatedAtUtc)
            : settings.UpdatedAtUtc;
        if (newest.Count > 0)
        {
            var fetched = newest.Max(kv => kv.Value.FetchedAtUtc);
            if (fetched > stamp) stamp = fetched;
        }

        var latest = newest.Count == 0
            ? null
            : newest.Values.OrderByDescending(r => r.FetchedAtUtc).First();

        var rows = currencies.Select(c =>
        {
            newest.TryGetValue(c.Code, out var rate);
            return MapCurrency(c, rate);
        }).ToList();

        return new MoneyContextDto(settings.DefaultCurrencyCode, rows, stamp, latest?.Source,
            settings.RatesAutoRefresh, settings.RatesSource);
    }

    public async Task<FxRefreshResultDto> RefreshRatesAsync(CancellationToken ct = default)
    {
        Require(Permissions.SettingsManage);

        var result = await fx.RefreshAsync(ct);

        return new FxRefreshResultDto(result.Ok, result.Source, result.FetchedAtUtc,
            result.Changes.Select(c => new FxRateChangeDto(c.Code, c.From, c.To, c.DeltaPercent)).ToList(),
            result.Unpriced, result.Error, result.Warning);
    }

    public async Task<MoneyContextDto> UpdateRatesAsync(UpdateRatesRequest request, CancellationToken ct = default)
    {
        Require(Permissions.SettingsManage);

        var source = (request.Source ?? string.Empty).Trim();
        if (source.Length == 0) source = FxRateProviders.DefaultSource;
        if (FxRateProviders.Resolve(source).UrlTemplate is null)
            throw new DomainRuleException(
                $"منبع نرخ ارز «{source}» شناخته‌شده نیست. یا {FxRateProviders.ErApi} را بگذارید یا آدرس کامل را " +
                "با جای‌نهاد ارز پایه وارد کنید.");

        var settings = await WorkspaceAsync(ct);
        var now = DateTime.UtcNow;
        var changes = new List<string>();
        Track(changes, "به‌روزرسانی خودکار نرخ", settings.RatesAutoRefresh, request.AutoRefresh);
        Track(changes, "منبع نرخ ارز", settings.RatesSource, source);

        settings.RatesAutoRefresh = request.AutoRefresh;
        settings.RatesSource = source;
        settings.UpdatedAtUtc = now;

        Db.Activities.Add(Activity.Create(ActivityType.StatusChange, "تنظیمات نرخ ارز بروزرسانی شد", now, ActorId,
            body: changes.Count == 0 ? "مقداری تغییر نکرد." : string.Join(" · ", changes),
            metadata: new { changes }));

        await Db.SaveChangesAsync(ct);
        MoneyConverter.InvalidateRates(cache);

        return await GetMoneyContextAsync(ct);
    }

    public async Task<IReadOnlyList<PipelineStageDto>> ListStagesAsync(CancellationToken ct = default)
    {
        Require(Permissions.DealsView);

        var stages = await Db.PipelineStages.AsNoTracking()
            .OrderBy(s => s.SortOrder).ThenBy(s => s.Name).ToListAsync(ct);

        // Amounts stay raw here and go through the rate table in memory afterwards.
        var deals = await Scoped(Db.Opportunities)
            .Select(o => new { o.StageId, o.Status, o.Amount, o.CurrencyCode }).ToListAsync(ct);
        var byStage = deals.GroupBy(d => d.StageId).ToDictionary(g => g.Key,
            g => (IReadOnlyList<DealRow>)g.Select(d => new DealRow(d.StageId, d.Status, d.Amount, d.CurrencyCode))
                .ToList());

        return stages.Select(s => MapStage(s, byStage.GetValueOrDefault(s.Id) ?? [])).ToList();
    }

    public async Task<PipelineStageDto> CreateStageAsync(UpsertPipelineStageRequest request,
        CancellationToken ct = default)
    {
        Require(Permissions.SettingsManage);
        var name = RequireValue(request.Name, "نام مرحله");
        ValidateStageFlags(request);

        if (await Db.PipelineStages.AnyAsync(s => s.Name == name, ct))
            throw new DomainRuleException($"مرحله‌ای با نام «{name}» از قبل در خطوط فروش وجود دارد.");

        var stage = new PipelineStage
        {
            Name = name,
            Color = Clean(request.Color),
            Probability = Math.Clamp(request.Probability, 0, 100),
            IsWon = request.IsWon,
            IsLost = request.IsLost,
            SortOrder = request.SortOrder != 0 ? request.SortOrder : await NextStageOrderAsync(ct),
            IsActive = request.IsActive
        };

        Db.PipelineStages.Add(stage);
        await Db.SaveChangesAsync(ct);
        return MapStage(stage, []);
    }

    public async Task<PipelineStageDto> UpdateStageAsync(Guid id, UpsertPipelineStageRequest request,
        CancellationToken ct = default)
    {
        Require(Permissions.SettingsManage);
        var stage = await Db.PipelineStages.FirstOrDefaultAsync(s => s.Id == id, ct)
                    ?? throw new NotFoundException(nameof(PipelineStage), id);
        var name = RequireValue(request.Name, "نام مرحله");
        ValidateStageFlags(request);

        if (await Db.PipelineStages.AnyAsync(s => s.Name == name && s.Id != id, ct))
            throw new DomainRuleException($"مرحله‌ای با نام «{name}» از قبل در خطوط فروش وجود دارد.");

        stage.Name = name;
        stage.Color = Clean(request.Color);
        stage.Probability = Math.Clamp(request.Probability, 0, 100);
        stage.IsWon = request.IsWon;
        stage.IsLost = request.IsLost;
        stage.SortOrder = request.SortOrder;
        stage.IsActive = request.IsActive;

        await Db.SaveChangesAsync(ct);
        return MapStage(stage, []);
    }

    public async Task DeleteStageAsync(Guid id, CancellationToken ct = default)
    {
        Require(Permissions.SettingsManage);
        var stage = await Db.PipelineStages.FirstOrDefaultAsync(s => s.Id == id, ct)
                    ?? throw new NotFoundException(nameof(PipelineStage), id);

        // Integrity counts ignore the data scope: a deal the caller cannot see still points here.
        var open = await Db.Opportunities.CountAsync(o => o.StageId == id && o.Status == OpportunityStatus.Open, ct);
        if (open > 0)
            throw new DomainRuleException(
                $"مرحله «{stage.Name}» هنوز {open} فرصت باز دارد؛ پیش از حذف، آن‌ها را به مرحله دیگری منتقل کنید.");

        var closed = await Db.Opportunities.CountAsync(o => o.StageId == id, ct);
        if (closed > 0)
            throw new DomainRuleException(
                $"مرحله «{stage.Name}» بخشی از تاریخچه {closed} فرصت بسته‌شده است؛ به‌جای حذف آن را غیرفعال کنید.");

        Db.PipelineStages.Remove(stage);
        await Db.SaveChangesAsync(ct);
    }

    public async Task ReorderStagesAsync(IReadOnlyList<Guid> stageIdsInOrder, CancellationToken ct = default)
    {
        Require(Permissions.SettingsManage);
        if (stageIdsInOrder.Count == 0) return;

        var ids = stageIdsInOrder.ToArray();
        if (ids.Distinct().Count() != ids.Length)
            throw new DomainRuleException("در ترتیب مراحل، یک مرحله تکراری وجود دارد.");

        var stages = await Db.PipelineStages.Where(s => ids.Contains(s.Id)).ToListAsync(ct);
        if (stages.Count != ids.Length)
            throw new DomainRuleException("یکی از مراحل دیگر وجود ندارد؛ خطوط فروش را نوسازی کنید.");

        var byId = stages.ToDictionary(s => s.Id);
        for (var i = 0; i < ids.Length; i++) byId[ids[i]].SortOrder = i;

        await Db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<LeadSourceDto>> ListSourcesAsync(CancellationToken ct = default)
    {
        Require(Permissions.LeadsView);

        var sources = await Db.LeadSources.AsNoTracking()
            .OrderBy(s => s.SortOrder).ThenBy(s => s.Name).ToListAsync(ct);
        var leads = await Scoped(Db.Leads)
            .Where(l => l.LeadSourceId != null)
            .Select(l => l.LeadSourceId!.Value).ToListAsync(ct);
        var counts = leads.GroupBy(id => id).ToDictionary(g => g.Key, g => g.Count());

        return sources.Select(s => new LeadSourceDto(s.Id, s.Name, s.Color, s.SortOrder, s.IsActive,
            counts.GetValueOrDefault(s.Id))).ToList();
    }

    public async Task<LeadSourceDto> CreateSourceAsync(UpsertLeadSourceRequest request, CancellationToken ct = default)
    {
        Require(Permissions.SettingsManage);
        var name = RequireValue(request.Name, "نام منبع");

        if (await Db.LeadSources.AnyAsync(s => s.Name == name, ct))
            throw new DomainRuleException($"منبع سرنخی با نام «{name}» از قبل وجود دارد.");

        var source = new LeadSource
        {
            Name = name,
            Color = Clean(request.Color),
            SortOrder = request.SortOrder != 0 ? request.SortOrder : await NextSourceOrderAsync(ct),
            IsActive = request.IsActive
        };

        Db.LeadSources.Add(source);
        await Db.SaveChangesAsync(ct);
        return new LeadSourceDto(source.Id, source.Name, source.Color, source.SortOrder, source.IsActive, 0);
    }

    public async Task<LeadSourceDto> UpdateSourceAsync(Guid id, UpsertLeadSourceRequest request,
        CancellationToken ct = default)
    {
        Require(Permissions.SettingsManage);
        var source = await Db.LeadSources.FirstOrDefaultAsync(s => s.Id == id, ct)
                     ?? throw new NotFoundException(nameof(LeadSource), id);
        var name = RequireValue(request.Name, "نام منبع");

        if (await Db.LeadSources.AnyAsync(s => s.Name == name && s.Id != id, ct))
            throw new DomainRuleException($"منبع سرنخی با نام «{name}» از قبل وجود دارد.");

        source.Name = name;
        source.Color = Clean(request.Color);
        source.SortOrder = request.SortOrder;
        source.IsActive = request.IsActive;

        var leadCount = await Scoped(Db.Leads).CountAsync(l => l.LeadSourceId == id, ct);
        await Db.SaveChangesAsync(ct);
        return new LeadSourceDto(source.Id, source.Name, source.Color, source.SortOrder, source.IsActive, leadCount);
    }

    public async Task DeleteSourceAsync(Guid id, CancellationToken ct = default)
    {
        Require(Permissions.SettingsManage);
        var source = await Db.LeadSources.FirstOrDefaultAsync(s => s.Id == id, ct)
                     ?? throw new NotFoundException(nameof(LeadSource), id);

        var leads = await Db.Leads.CountAsync(l => l.LeadSourceId == id, ct);
        if (leads > 0)
            throw new DomainRuleException(
                $"منبع «{source.Name}» روی {leads} سرنخ تنظیم شده است؛ پیش از حذف، سرنخ‌ها را جابه‌جا کنید یا منبع را غیرفعال کنید.");

        var history = await Db.Accounts.CountAsync(a => a.LeadSourceId == id, ct)
                      + await Db.Contacts.CountAsync(c => c.LeadSourceId == id, ct)
                      + await Db.Opportunities.CountAsync(o => o.LeadSourceId == id, ct);
        if (history > 0)
            throw new DomainRuleException(
                $"منبع «{source.Name}» مشخص می‌کند {history} رکورد موجود از کجا آمده‌اند؛ به‌جای حذف آن را غیرفعال کنید.");

        Db.LeadSources.Remove(source);
        await Db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<CurrencyDto>> ListCurrenciesAsync(CancellationToken ct = default)
    {
        Require(Permissions.DealsView);
        var defaultCode = (await WorkspaceAsync(ct)).DefaultCurrencyCode;
        var newest = MoneyConverter.NewestRates(Db);

        var currencies = await Db.Currencies.AsNoTracking().OrderBy(c => c.SortOrder).ThenBy(c => c.Code)
            .ToListAsync(ct);

        return currencies
            .Select(c => MapCurrency(c, newest.GetValueOrDefault(c.Code)) with { IsDefault = c.Code == defaultCode })
            .ToList();
    }

    public async Task<CurrencyDto> UpsertCurrencyAsync(UpsertCurrencyRequest request, CancellationToken ct = default)
    {
        Require(Permissions.SettingsManage);
        var code = NormalizeCode(request.Code);
        var name = RequireValue(request.Name, "نام ارز");

        if (request.ToDefaultRate <= 0m)
            throw new DomainRuleException($"نرخ ارز {code} باید بزرگ‌تر از صفر باشد.");

        var currency = await Db.Currencies.FirstOrDefaultAsync(c => c.Code == code, ct);
        var isNew = currency is null;
        if (currency is null)
        {
            currency = new Currency { Code = code };
            Db.Currencies.Add(currency);
        }

        var previousRate = currency.ToDefaultRate;
        var settings = await WorkspaceAsync(ct);
        currency.Name = name;
        currency.Symbol = Clean(request.Symbol) ?? string.Empty;
        currency.ToDefaultRate = request.ToDefaultRate;
        currency.MinorUnits = Math.Clamp(request.MinorUnits, 0, 4);
        currency.SortOrder = request.SortOrder;
        currency.IsActive = request.IsActive;

        // The workspace must always have a default: unsetting it here is a no-op, use the
        // settings endpoint or another currency to move the default.
        if (request.IsDefault) await ApplyDefaultCurrencyAsync(settings, code, ct);
        else if (!settings.DefaultCurrencyCode.Equals(code, StringComparison.OrdinalIgnoreCase)) currency.IsDefault = false;

        // Hand-entered rates belong in the same history as fetched ones, so «منبع» on a row is never blank and a
        // later refresh can show what it replaced.
        if (isNew || previousRate != currency.ToDefaultRate)
            Db.CurrencyRates.Add(FxRateSync.ManualRow(code, isNew ? null : previousRate, currency.ToDefaultRate));

        await Db.SaveChangesAsync(ct);
        MoneyConverter.InvalidateRates(cache);

        return MapCurrency(currency);
    }

    public async Task DeleteCurrencyAsync(string code, CancellationToken ct = default)
    {
        Require(Permissions.SettingsManage);
        var normalized = NormalizeCode(code);
        var currency = await Db.Currencies.FirstOrDefaultAsync(c => c.Code == normalized, ct)
                       ?? throw new NotFoundException(nameof(Currency), normalized);

        var settings = await WorkspaceAsync(ct);
        if (currency.IsDefault || settings.DefaultCurrencyCode.Equals(normalized, StringComparison.OrdinalIgnoreCase))
            throw new DomainRuleException(
                $"{normalized} ارز پیش‌فرض فضای کاری است؛ پیش از حذف، ارز پیش‌فرض دیگری انتخاب کنید.");

        var deals = await Db.Opportunities.CountAsync(o => o.CurrencyCode == normalized, ct);
        var leads = await Db.Leads.CountAsync(l => l.CurrencyCode == normalized, ct);
        if (deals + leads > 0)
            throw new DomainRuleException(
                $"{normalized} در {deals} فرصت و {leads} سرنخ استفاده می‌شود؛ به‌جای حذف آن را غیرفعال کنید.");

        Db.Currencies.Remove(currency);
        await Db.SaveChangesAsync(ct);
        MoneyConverter.InvalidateRates(cache);
    }

    /// <summary>Single settings row, created on first use so a fresh database needs no seed step.</summary>
    private async Task<WorkspaceSettings> WorkspaceAsync(CancellationToken ct)
    {
        var existing = await Db.WorkspaceSettings.FirstOrDefaultAsync(ct);
        if (existing is not null) return existing;

        var created = new WorkspaceSettings { Id = 1, UpdatedAtUtc = DateTime.UtcNow };
        Db.WorkspaceSettings.Add(created);
        try
        {
            await Db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Two requests racing on an empty workspace: the loser reads the winner's row.
            Db.Entry(created).State = EntityState.Detached;
            return await Db.WorkspaceSettings.FirstAsync(ct);
        }

        return created;
    }

    private async Task ApplyDefaultCurrencyAsync(WorkspaceSettings settings, string code, CancellationToken ct)
    {
        var others = await Db.Currencies.Where(c => c.IsDefault && c.Code != code).ToListAsync(ct);
        foreach (var other in others) other.IsDefault = false;

        var target = await Db.Currencies.FirstOrDefaultAsync(c => c.Code == code, ct);
        if (target is not null) target.IsDefault = true;

        settings.DefaultCurrencyCode = code;
        settings.UpdatedAtUtc = DateTime.UtcNow;
    }

    private async Task<int> NextStageOrderAsync(CancellationToken ct)
        => await Db.PipelineStages.AnyAsync(ct) ? await Db.PipelineStages.MaxAsync(s => s.SortOrder, ct) + 1 : 1;

    private async Task<int> NextSourceOrderAsync(CancellationToken ct)
        => await Db.LeadSources.AnyAsync(ct) ? await Db.LeadSources.MaxAsync(s => s.SortOrder, ct) + 1 : 1;

    private static void ValidateStageFlags(UpsertPipelineStageRequest request)
    {
        if (request.IsWon && request.IsLost)
            throw new DomainRuleException("یک مرحله نمی‌تواند همزمان «برده» و «باخته» باشد.");
    }

    private PipelineStageDto MapStage(PipelineStage stage, IReadOnlyList<DealRow> deals)
        => new(stage.Id, stage.Name, stage.Color, stage.Probability, stage.IsWon, stage.IsLost, stage.SortOrder,
            stage.IsActive, deals.Count,
            // Pipeline value only counts deals that are still in flight.
            Math.Round(deals.Where(d => d.Status == OpportunityStatus.Open)
                .Sum(d => money.ToDefault(d.Amount, d.CurrencyCode)), 2, MidpointRounding.AwayFromZero));

    private static CurrencyDto MapCurrency(Currency currency, CurrencyRate? rate = null)
        => new(currency.Code, currency.Name, currency.Symbol, currency.ToDefaultRate, currency.MinorUnits,
            currency.IsDefault, currency.IsActive, currency.SortOrder, rate?.Source, rate?.FetchedAtUtc);

    private async Task<WorkspaceSettingsDto> MapAsync(WorkspaceSettings settings, CancellationToken ct)
    {
        var name = await Db.Currencies.AsNoTracking().Where(c => c.Code == settings.DefaultCurrencyCode)
            .Select(c => c.Name).FirstOrDefaultAsync(ct);

        return new WorkspaceSettingsDto(settings.WorkspaceName, settings.TimeZoneId, settings.DefaultCurrencyCode,
            name, settings.WeekStartsOn, settings.FollowUpRemindersEnabled, settings.ReminderMinutesBeforeCall,
            settings.MonthlyRevenueTarget, settings.UpdatedAtUtc);
    }

    private static void Track(ICollection<string> changes, string field, object before, object after)
    {
        if (!Equals(before, after)) changes.Add($"{field}: {before} → {after}");
    }

    private static string NormalizeCode(string? value)
    {
        var code = (value ?? string.Empty).Trim().ToUpperInvariant();
        if (!CurrencyCodePattern.IsMatch(code))
            throw new DomainRuleException("کد ارز باید دقیقاً سه حرف باشد، مثلاً IRR.");
        return code;
    }

    private static string RequireValue(string value, string field)
    {
        if (string.IsNullOrWhiteSpace(value)) throw new DomainRuleException($"فیلد {field} الزامی است.");
        return value.Trim();
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
