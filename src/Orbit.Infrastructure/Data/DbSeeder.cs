using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Orbit.Application;
using Orbit.Domain;
using Orbit.Domain.Common;
using Orbit.Domain.Crm;
using Orbit.Domain.Identity;
using Orbit.Infrastructure.Auth;
using Orbit.Infrastructure.Webhooks;

namespace Orbit.Infrastructure.Data;

/// <summary>
/// Seeds the production baseline (workspace settings, currencies, pipeline stages, lead
/// sources and the six team accounts) and, only when demo mode is on, the full fictional
/// CRM dataset the design screens show. Demo data is optional and safe to skip in
/// production: a workspace runs entirely on the baseline rows. All seeded logins share the
/// development password <c>Orbit@2026</c>; change it immediately anywhere other than local.
/// The seeder is idempotent — it exits as soon as any user exists, so it never touches a
/// populated database twice.
/// </summary>
public sealed class DbSeeder(OrbitDbContext db)
{
    // Shared development password for the seeded accounts. It is only ever hashed into
    // local/demo databases.
    private const string DevPassword = "Orbit@2026";

    /// <summary>
    /// Runs the seeder. <paramref name="seedDemo"/> controls the optional fictional CRM
    /// dataset; the baseline is always written.
    /// </summary>
    public async Task RunAsync(bool seedDemo, ILogger logger, CancellationToken ct)
    {
        if (await db.Users.AnyAsync(ct))
        {
            logger.LogInformation("بذرگذاری رد شد: داده‌های کاربری از پیش در پایگاه داده وجود دارد.");
            return;
        }

        var now = DateTime.UtcNow;

        db.WorkspaceSettings.Add(Settings(now));
        var currencies = Currencies();
        db.Currencies.AddRange(currencies);
        var stages = Stages();
        db.PipelineStages.AddRange(stages);
        var sources = LeadSources();
        db.LeadSources.AddRange(sources);
        var users = Users(now);
        db.Users.AddRange(users);

        if (seedDemo)
        {
            var accounts = Accounts(users, sources, now);
            var contacts = Contacts(users, sources, now);
            var relationships = Relationships(accounts, contacts, now);
            var leads = Leads(users, sources, accounts, contacts, now);
            var opportunities = Opportunities(users, accounts, stages, sources, leads, now);
            var opportunityContacts = OpportunityContacts(opportunities, relationships, now);
            var calls = Calls(users, leads, accounts, contacts, opportunities, now);
            var tasks = TaskItems(users, leads, accounts, contacts, opportunities, calls, now);
            var notes = Notes(users, leads, accounts, contacts, opportunities, now);
            var reminders = Reminders(calls, tasks, now);
            var activities = Activities(accounts, leads, opportunities, calls, notes, tasks, now);

            db.Accounts.AddRange(accounts);
            db.Contacts.AddRange(contacts);
            db.Relationships.AddRange(relationships);
            db.Leads.AddRange(leads);
            db.Opportunities.AddRange(opportunities);
            db.OpportunityContacts.AddRange(opportunityContacts);
            db.Calls.AddRange(calls);
            db.Tasks.AddRange(tasks);
            db.Notes.AddRange(notes);
            db.Reminders.AddRange(reminders);
            db.Activities.AddRange(activities);

            MessagingScenario(db, users, accounts, contacts, leads, opportunities, now);
            TelefonchyScenario(db, users, accounts, contacts, leads, opportunities, now);
            IntegrationScenario(db, users, accounts, contacts, leads, stages, opportunities, calls, tasks, now);
            AccessScenario(db, users, accounts, leads, opportunities, currencies, now);
        }

        await db.SaveChangesAsync(ct);
        logger.LogInformation("بذرگذاری پایگاه داده انجام شد (داده نمایشی: {Demo}).", seedDemo);
    }

    // ---------------------------------------------------------------- baseline

    private static WorkspaceSettings Settings(DateTime now) => new()
    {
        Id = 1,
        WorkspaceName = "فضای کاری اوربیت",
        TimeZoneId = "Asia/Tehran",
        // "IRR" = Orbit.Domain.Crm.Currencies.Default, spelled literally because the
        // private Currencies() factory below shadows that type name in this class.
        DefaultCurrencyCode = "IRR",
        WeekStartsOn = 6,
        FollowUpRemindersEnabled = true,
        ReminderMinutesBeforeCall = 15,
        MonthlyRevenueTarget = 8_000_000_000m,
        LogoColor = "#5546DE",
        UpdatedAtUtc = now
    };

    private static List<Currency> Currencies()
    {
        // ToDefaultRate values are static placeholders an administrator must correct in
        // Settings; they are NOT live market data and must never be used for invoicing.
        return
        [
            new Currency { Id = Guid.NewGuid(), Code = "IRR", Name = "ریال ایران", Symbol = "ریال",
                ToDefaultRate = 1m, MinorUnits = 0, IsDefault = true, SortOrder = 1 },
            new Currency { Id = Guid.NewGuid(), Code = "USD", Name = "دلار آمریکا", Symbol = "$",
                ToDefaultRate = 1_150_000m, MinorUnits = 2, SortOrder = 2 },
            new Currency { Id = Guid.NewGuid(), Code = "EUR", Name = "یورو", Symbol = "€",
                ToDefaultRate = 1_240_000m, MinorUnits = 2, SortOrder = 3 },
            new Currency { Id = Guid.NewGuid(), Code = "AED", Name = "درهم امارات", Symbol = "د.إ",
                ToDefaultRate = 313_000m, MinorUnits = 2, SortOrder = 4 },
            new Currency { Id = Guid.NewGuid(), Code = "GBP", Name = "پوند انگلستان", Symbol = "£",
                ToDefaultRate = 1_460_000m, MinorUnits = 2, SortOrder = 5 },
            new Currency { Id = Guid.NewGuid(), Code = "CNY", Name = "یوان چین", Symbol = "¥",
                ToDefaultRate = 160_000m, MinorUnits = 2, SortOrder = 6 }
        ];
    }

    private static List<PipelineStage> Stages()
    {
        return
        [
            new PipelineStage { Id = Guid.NewGuid(), Name = "سرنخ جدید", Probability = 10, Color = "#657087", SortOrder = 1, IsActive = true },
            new PipelineStage { Id = Guid.NewGuid(), Name = "تماس گرفته شد", Probability = 20, Color = "#5546DE", SortOrder = 2, IsActive = true },
            new PipelineStage { Id = Guid.NewGuid(), Name = "واجد شرایط", Probability = 40, Color = "#5546DE", SortOrder = 3, IsActive = true },
            new PipelineStage { Id = Guid.NewGuid(), Name = "نیازسنجی", Probability = 55, Color = "#147D61", SortOrder = 4, IsActive = true },
            new PipelineStage { Id = Guid.NewGuid(), Name = "ارسال پیشنهاد", Probability = 70, Color = "#147D61", SortOrder = 5, IsActive = true },
            new PipelineStage { Id = Guid.NewGuid(), Name = "مذاکره", Probability = 85, Color = "#B54708", SortOrder = 6, IsActive = true },
            new PipelineStage { Id = Guid.NewGuid(), Name = "برده", Probability = 100, Color = "#147D61", SortOrder = 7, IsActive = true, IsWon = true },
            new PipelineStage { Id = Guid.NewGuid(), Name = "باخته", Probability = 0, Color = "#B42318", SortOrder = 8, IsActive = true, IsLost = true }
        ];
    }

    private static List<LeadSource> LeadSources()
    {
        string[] names = ["وب‌سایت", "ارجاع مشتری", "نمایشگاه صنعتی", "تماس سرد", "لینکدین", "اینستاگرام", "بازاریابی ایمیلی", "شرکای تجاری"];
        var list = new List<LeadSource>(names.Length);
        for (var i = 0; i < names.Length; i++)
        {
            list.Add(new LeadSource { Id = Guid.NewGuid(), Name = names[i], SortOrder = i + 1, IsActive = true });
        }

        return list;
    }

    private static List<User> Users(DateTime now)
    {
        var admin = new User { Id = Guid.NewGuid(), UserName = "admin", Email = "admin@orbit.local",
            DisplayName = "مدیر سیستم", Role = UserRole.Administrator, JobTitle = "مدیر سیستم",
            AvatarColor = "#5546DE", IsActive = true, TimeZoneId = "Asia/Tehran", Language = "fa",
            CreatedAtUtc = now.AddDays(-180), CreatedById = Guid.NewGuid() };

        var alex = new User { Id = Guid.NewGuid(), UserName = "alex.morgan", Email = "alex.morgan@orbit.local",
            DisplayName = "الکس مورگان", Role = UserRole.SalesManager, JobTitle = "مدیر فروش", ManagerId = admin.Id,
            AvatarColor = "#2E90FA", IsActive = true, TimeZoneId = "Asia/Tehran", Language = "fa",
            CreatedAtUtc = now.AddDays(-170), CreatedById = admin.Id };

        var jordan = new User { Id = Guid.NewGuid(), UserName = "jordan.ellis", Email = "jordan.ellis@orbit.local",
            DisplayName = "جردن الس", Role = UserRole.SalesManager, JobTitle = "مدیر فروش", ManagerId = admin.Id,
            AvatarColor = "#7A5AF8", IsActive = true, TimeZoneId = "Asia/Tehran", Language = "fa",
            CreatedAtUtc = now.AddDays(-170), CreatedById = admin.Id };

        var jamie = new User { Id = Guid.NewGuid(), UserName = "jamie.rivera", Email = "jamie.rivera@orbit.local",
            DisplayName = "جیمی ریورا", Role = UserRole.SalesRepresentative, JobTitle = "کارشناس فروش", ManagerId = alex.Id,
            AvatarColor = "#147D61", IsActive = true, TimeZoneId = "Asia/Tehran", Language = "fa",
            CreatedAtUtc = now.AddDays(-160), CreatedById = admin.Id };

        var taylor = new User { Id = Guid.NewGuid(), UserName = "taylor.brooks", Email = "taylor.brooks@orbit.local",
            DisplayName = "تیلور بروکس", Role = UserRole.SalesRepresentative, JobTitle = "کارشناس فروش", ManagerId = alex.Id,
            AvatarColor = "#B54708", IsActive = true, TimeZoneId = "Asia/Tehran", Language = "fa",
            CreatedAtUtc = now.AddDays(-150), CreatedById = admin.Id };

        var sam = new User { Id = Guid.NewGuid(), UserName = "sam.wilson", Email = "sam.wilson@orbit.local",
            DisplayName = "سم ویلسون", Role = UserRole.SalesRepresentative, JobTitle = "کارشناس فروش", ManagerId = jordan.Id,
            AvatarColor = "#B42318", IsActive = true, TimeZoneId = "Asia/Tehran", Language = "fa",
            CreatedAtUtc = now.AddDays(-150), CreatedById = admin.Id };

        var users = new List<User> { admin, alex, jordan, jamie, taylor, sam };
        var hasher = new PasswordHasher<User>();
        foreach (var user in users)
        {
            user.PasswordHash = hasher.HashPassword(user, DevPassword);
        }

        return users;
    }

    // ---------------------------------------------------------------- demo: accounts and people

    private static List<Account> Accounts(List<User> users, List<LeadSource> sources, DateTime now)
    {
        var admin = users[0];
        var jamie = users[3];
        var taylor = users[4];
        var sam = users[5];

        var list = new List<Account>
        {
            new() { Id = Guid.NewGuid(), Name = "آسمان پارس", Type = AccountType.Corporate, Status = AccountStatus.Active,
                Industry = "حمل‌ونقل هوایی", City = "تهران", Website = "https://asemanpars.example", Phone = "021-44120000",
                Email = "info@asemanpars.example", NationalId = "1010123456", EmployeeRange = "200-500",
                LeadSourceId = sources[0].Id, OwnerId = jamie.Id, CustomerSinceUtc = now.AddDays(-40),
                Notes = "مشتری کلیدی؛ قرارداد سالانه خدمات.", CreatedAtUtc = now.AddDays(-95), CreatedById = admin.Id },
            new() { Id = Guid.NewGuid(), Name = "نوردست لب", Type = AccountType.Corporate, Status = AccountStatus.Active,
                Industry = "آرایشی و بهداشتی", City = "تهران", Website = "https://nordstarlab.example", Phone = "021-22880000",
                Email = "sales@nordstarlab.example", NationalId = "1020234567", EmployeeRange = "50-120",
                LeadSourceId = sources[1].Id, OwnerId = taylor.Id, CustomerSinceUtc = now.AddDays(-75),
                CreatedAtUtc = now.AddDays(-120), CreatedById = admin.Id },
            new() { Id = Guid.NewGuid(), Name = "ورتکس گروپ", Type = AccountType.Corporate, Status = AccountStatus.Active,
                Industry = "فناوری اطلاعات", City = "کرج", Website = "https://vertexgroup.example", Phone = "026-32100000",
                Email = "hello@vertexgroup.example", NationalId = "1030345678", EmployeeRange = "120-200",
                LeadSourceId = sources[4].Id, OwnerId = jamie.Id,
                CreatedAtUtc = now.AddDays(-110), CreatedById = admin.Id },
            new() { Id = Guid.NewGuid(), Name = "برایت‌ساید", Type = AccountType.Corporate, Status = AccountStatus.Active,
                Industry = "روشنایی و برق", City = "اصفهان", Website = "https://brightside.example", Phone = "031-33400000",
                Email = "info@brightside.example", NationalId = "1040456789", EmployeeRange = "30-50",
                LeadSourceId = sources[2].Id, OwnerId = sam.Id,
                CreatedAtUtc = now.AddDays(-90), CreatedById = admin.Id },
            new() { Id = Guid.NewGuid(), Name = "مریدین سلامت", Type = AccountType.Corporate, Status = AccountStatus.Active,
                Industry = "تجهیزات پزشکی", City = "شیراز", Website = "https://meridianhealth.example", Phone = "071-43200000",
                Email = "contact@meridianhealth.example", NationalId = "1050567890", EmployeeRange = "50-120",
                LeadSourceId = sources[7].Id, OwnerId = taylor.Id,
                CreatedAtUtc = now.AddDays(-80), CreatedById = admin.Id },
            new() { Id = Guid.NewGuid(), Name = "آتلس استودیو", Type = AccountType.Corporate, Status = AccountStatus.Prospect,
                Industry = "طراحی و تبلیغات", City = "تهران", Website = "https://atlasstudio.example", Phone = "021-77660000",
                Email = "hi@atlasstudio.example", NationalId = "1060678901", EmployeeRange = "10-30",
                LeadSourceId = sources[5].Id, OwnerId = jamie.Id,
                CreatedAtUtc = now.AddDays(-45), CreatedById = admin.Id },
            new() { Id = Guid.NewGuid(), Name = "کلوآر تک", Type = AccountType.Corporate, Status = AccountStatus.Active,
                Industry = "نرم‌افزار و IT", City = "مشهد", Website = "https://cloudartech.example", Phone = "051-38400000",
                Email = "sales@cloudartech.example", NationalId = "1070789012", EmployeeRange = "200-500",
                LeadSourceId = sources[0].Id, OwnerId = sam.Id, CustomerSinceUtc = now.AddDays(-110),
                Notes = "قرارداد پشتیبانی انعطاف‌پذیر.", CreatedAtUtc = now.AddDays(-150), CreatedById = admin.Id },
            new() { Id = Guid.NewGuid(), Name = "سومیت انرژی", Type = AccountType.Corporate, Status = AccountStatus.Active,
                Industry = "نفت و انرژی", City = "اهواز", Website = "https://summitenergy.example", Phone = "061-32200000",
                Email = "info@summitenergy.example", NationalId = "1080890123", EmployeeRange = "500+",
                LeadSourceId = sources[3].Id, OwnerId = jamie.Id, CustomerSinceUtc = now.AddDays(-140),
                CreatedAtUtc = now.AddDays(-160), CreatedById = admin.Id },
            new() { Id = Guid.NewGuid(), Name = "فیلدورک", Type = AccountType.Corporate, Status = AccountStatus.Prospect,
                Industry = "ابزار دقیق", City = "تبریز", Website = "https://fieldork.example", Phone = "041-33300000",
                Email = "office@fieldork.example", NationalId = "1090901234", EmployeeRange = "30-50",
                LeadSourceId = sources[2].Id, OwnerId = taylor.Id,
                CreatedAtUtc = now.AddDays(-60), CreatedById = admin.Id },
            new() { Id = Guid.NewGuid(), Name = "وست‌هیون", Type = AccountType.Individual, Status = AccountStatus.Prospect,
                Industry = "مشاوره مدیریت", City = "تهران", Phone = "09122003040", Email = "m.rezapour@example.ir",
                NationalId = "1980034512", EmployeeRange = "1-10",
                LeadSourceId = sources[6].Id, OwnerId = sam.Id,
                CreatedAtUtc = now.AddDays(-25), CreatedById = admin.Id },
            new() { Id = Guid.NewGuid(), Name = "لومن دیزاین", Type = AccountType.Corporate, Status = AccountStatus.Active,
                Industry = "دکوراسیون داخلی", City = "تهران", Website = "https://lumendesign.example", Phone = "021-88770000",
                Email = "studio@lumendesign.example", NationalId = "1101012345", EmployeeRange = "10-30",
                LeadSourceId = sources[5].Id, OwnerId = jamie.Id,
                CreatedAtUtc = now.AddDays(-70), CreatedById = admin.Id },
            new() { Id = Guid.NewGuid(), Name = "اکور سبز", Type = AccountType.Corporate, Status = AccountStatus.Inactive,
                Industry = "کشاورزی و صنایع غذایی", City = "رشت", Website = "https://acorgreen.example", Phone = "013-33400000",
                Email = "farm@acorgreen.example", NationalId = "1111123456", EmployeeRange = "50-120",
                LeadSourceId = sources[7].Id, OwnerId = taylor.Id,
                Notes = "تماس‌ها بی‌پاسخ مانده؛ بررسی مجدد در فصل آینده.", CreatedAtUtc = now.AddDays(-130), CreatedById = admin.Id },
            new() { Id = Guid.NewGuid(), Name = "ساحل کار", Type = AccountType.Individual, Status = AccountStatus.Churned,
                Industry = "بازرگانی", City = "بندرعباس", Phone = "07633400000", Email = "trade@sahelkar.example",
                NationalId = "1121234567", EmployeeRange = "1-10",
                LeadSourceId = sources[3].Id, OwnerId = sam.Id,
                CreatedAtUtc = now.AddDays(-200), CreatedById = admin.Id },
            new() { Id = Guid.NewGuid(), Name = "نووس آنالیتیکس", Type = AccountType.Corporate, Status = AccountStatus.Prospect,
                Industry = "داده و تحلیل", City = "تهران", Website = "https://noosanalytics.example", Phone = "021-91000000",
                Email = "data@noosanalytics.example", NationalId = "1131345678", EmployeeRange = "30-50",
                LeadSourceId = sources[4].Id, OwnerId = jamie.Id,
                CreatedAtUtc = now.AddDays(-35), CreatedById = admin.Id }
        };

        return list;
    }

    private static List<Contact> Contacts(List<User> users, List<LeadSource> sources, DateTime now)
    {
        var jamie = users[3];
        var taylor = users[4];
        var sam = users[5];
        var reps = new[] { jamie, taylor, sam };

        (string First, string Last, string Local)[] names =
        [
            ("نگار", "احمدی", "negar.ahmadi"), ("رضا", "محمدی", "reza.muhammadi"), ("سارا", "کریمی", "sara.karimi"),
            ("مریم", "صادقی", "maryam.sadeghi"), ("حسین", "تهرانی", "hossein.tehrani"), ("الهه", "نوری", "elahe.nouri"),
            ("کامران", "رستمی", "kamran.rostami"), ("شیرین", "اکبری", "shirin.akbari"), ("بهروز", "قاسمی", "behrooz.ghasemi"),
            ("لیلا", "موسوی", "leila.mousavi"), ("فرهاد", "حسینی", "farhad.hosseini"), ("مینا", "رضایی", "mina.rezaei"),
            ("آرش", "جوادی", "arash.javadi"), ("پریا", "سلطانی", "paria.soltani"), ("کیوان", "نادری", "keivan.naderi"),
            ("نازنین", "امینی", "nazanin.amini"), ("سامان", "فتحی", "saman.fathi"), ("دنیا", "عباسی", "donya.abbasi")
        ];

        string[] domains =
        [
            "asemanpars.example", "asemanpars.example", "asemanpars.example", "nordstarlab.example",
            "nordstarlab.example", "vertexgroup.example", "vertexgroup.example", "brightside.example",
            "cloudartech.example", "meridianhealth.example", "meridianhealth.example", "meridianhealth.example",
            "atlasstudio.example", "summitenergy.example", "fieldork.example", "lumendesign.example",
            "acorgreen.example", "sahelkar.example"
        ];

        var list = new List<Contact>(names.Length);
        for (var i = 0; i < names.Length; i++)
        {
            var (first, last, local) = names[i];
            list.Add(new Contact
            {
                Id = Guid.NewGuid(),
                FirstName = first,
                LastName = last,
                // One unique email per person; the unique index stops duplicate people.
                Email = $"{local}@{domains[i]}",
                Mobile = $"0912{1000000 + i * 37}",
                City = i % 4 == 0 ? "تهران" : (i % 4 == 1 ? "کرج" : (i % 4 == 2 ? "اصفهان" : "شیراز")),
                PreferredChannel = i % 3 == 0 ? "ایمیل، سپس تلفن" : "تماس تلفنی",
                OwnerId = reps[i % 3].Id,
                LeadSourceId = sources[i % sources.Count].Id,
                CreatedAtUtc = now.AddDays(-80 + i * 2),
                CreatedById = users[0].Id
            });
        }

        list[0].BirthdayUtc = new DateTime(1988, 4, 18, 0, 0, 0, DateTimeKind.Utc);
        list[0].Notes = "به ایمیل سریع‌تر پاسخ می‌دهد.";
        list[1].Phone = "021-44120001";
        list[5].BirthdayUtc = new DateTime(1990, 11, 2, 0, 0, 0, DateTimeKind.Utc);
        list[12].PreferredChannel = "پیامک";

        return list;
    }

    private static List<AccountContactRelationship> Relationships(List<Account> accounts, List<Contact> contacts, DateTime now)
    {
        var adminId = accounts[0].CreatedById ?? Guid.NewGuid();

        // Exactly one active primary contact per company. One person (رضا محمدی, contacts[1])
        // holds links in two companies with different job titles; the decision maker of
        // آسمان پارس is deliberately a different person than its primary contact.
        // The unique index is (AccountId, ContactId, RelationshipType) — all triples below differ.
        var list = new List<AccountContactRelationship>
        {
            new() { Id = Guid.NewGuid(), AccountId = accounts[0].Id, ContactId = contacts[0].Id, JobTitle = "مدیر بازاریابی",
                RelationshipType = RelationshipType.PrimaryContact, IsPrimaryContact = true, StartDateUtc = now.AddDays(-95),
                CreatedById = adminId, CreatedAtUtc = now.AddDays(-95) },
            new() { Id = Guid.NewGuid(), AccountId = accounts[0].Id, ContactId = contacts[1].Id, JobTitle = "مدیرعامل",
                RelationshipType = RelationshipType.DecisionMaker, CanApproveBudget = true, StartDateUtc = now.AddDays(-95),
                CreatedById = adminId, CreatedAtUtc = now.AddDays(-95) },
            new() { Id = Guid.NewGuid(), AccountId = accounts[0].Id, ContactId = contacts[2].Id, JobTitle = "سرپرست فناوری",
                RelationshipType = RelationshipType.TechnicalEvaluator, CreatedById = adminId, CreatedAtUtc = now.AddDays(-80) },
            new() { Id = Guid.NewGuid(), AccountId = accounts[1].Id, ContactId = contacts[3].Id, JobTitle = "مدیر خرید",
                RelationshipType = RelationshipType.PrimaryContact, IsPrimaryContact = true, StartDateUtc = now.AddDays(-120),
                CreatedById = adminId, CreatedAtUtc = now.AddDays(-120) },
            new() { Id = Guid.NewGuid(), AccountId = accounts[1].Id, ContactId = contacts[1].Id, JobTitle = "عضو هیئت‌مدیره",
                RelationshipType = RelationshipType.Influencer, CanApproveBudget = true, StartDateUtc = now.AddDays(-120),
                Notes = "در دو شرکت هم‌زمان فعال است.", CreatedById = adminId, CreatedAtUtc = now.AddDays(-120) },
            new() { Id = Guid.NewGuid(), AccountId = accounts[1].Id, ContactId = contacts[4].Id, JobTitle = "کارشناس تدارکات",
                RelationshipType = RelationshipType.Procurement, StartDateUtc = now.AddDays(-200), CreatedById = adminId,
                CreatedAtUtc = now.AddDays(-200) },
            new() { Id = Guid.NewGuid(), AccountId = accounts[2].Id, ContactId = contacts[5].Id, JobTitle = "مدیر عملیات",
                RelationshipType = RelationshipType.PrimaryContact, IsPrimaryContact = true, CreatedById = adminId,
                CreatedAtUtc = now.AddDays(-110) },
            new() { Id = Guid.NewGuid(), AccountId = accounts[2].Id, ContactId = contacts[6].Id, JobTitle = "مدیرعامل",
                RelationshipType = RelationshipType.DecisionMaker, CanApproveBudget = true, CreatedById = adminId,
                CreatedAtUtc = now.AddDays(-110) },
            new() { Id = Guid.NewGuid(), AccountId = accounts[3].Id, ContactId = contacts[7].Id, JobTitle = "مدیر فروش",
                RelationshipType = RelationshipType.PrimaryContact, IsPrimaryContact = true, CreatedById = adminId,
                CreatedAtUtc = now.AddDays(-90) },
            new() { Id = Guid.NewGuid(), AccountId = accounts[4].Id, ContactId = contacts[9].Id, JobTitle = "مسئول فنی",
                RelationshipType = RelationshipType.PrimaryContact, IsPrimaryContact = true, CreatedById = adminId,
                CreatedAtUtc = now.AddDays(-80) },
            new() { Id = Guid.NewGuid(), AccountId = accounts[4].Id, ContactId = contacts[10].Id, JobTitle = "مدیر بیمارستان",
                RelationshipType = RelationshipType.DecisionMaker, CanApproveBudget = true, CreatedById = adminId,
                CreatedAtUtc = now.AddDays(-80) },
            new() { Id = Guid.NewGuid(), AccountId = accounts[4].Id, ContactId = contacts[11].Id, JobTitle = "مشاور خرید",
                RelationshipType = RelationshipType.Other, Status = RelationshipStatus.Ended, StartDateUtc = now.AddDays(-400),
                EndDateUtc = now.AddDays(-30), Notes = "از شرکت خارج شده؛ مخاطب جدید را جایگزین کنید.",
                CreatedById = adminId, CreatedAtUtc = now.AddDays(-400) },
            new() { Id = Guid.NewGuid(), AccountId = accounts[5].Id, ContactId = contacts[12].Id, JobTitle = "مدیر خلاقیت",
                RelationshipType = RelationshipType.PrimaryContact, IsPrimaryContact = true, CreatedById = adminId,
                CreatedAtUtc = now.AddDays(-45) },
            new() { Id = Guid.NewGuid(), AccountId = accounts[6].Id, ContactId = contacts[8].Id, JobTitle = "مدیر محصول",
                RelationshipType = RelationshipType.PrimaryContact, IsPrimaryContact = true, CreatedById = adminId,
                CreatedAtUtc = now.AddDays(-150) },
            new() { Id = Guid.NewGuid(), AccountId = accounts[7].Id, ContactId = contacts[13].Id, JobTitle = "مدیر پروژه",
                RelationshipType = RelationshipType.PrimaryContact, IsPrimaryContact = true, CreatedById = adminId,
                CreatedAtUtc = now.AddDays(-160) },
            new() { Id = Guid.NewGuid(), AccountId = accounts[8].Id, ContactId = contacts[14].Id, JobTitle = "مدیر کارخانه",
                RelationshipType = RelationshipType.PrimaryContact, IsPrimaryContact = true, CreatedById = adminId,
                CreatedAtUtc = now.AddDays(-60) },
            new() { Id = Guid.NewGuid(), AccountId = accounts[10].Id, ContactId = contacts[15].Id, JobTitle = "مؤسس",
                RelationshipType = RelationshipType.PrimaryContact, IsPrimaryContact = true, CreatedById = adminId,
                CreatedAtUtc = now.AddDays(-70) },
            new() { Id = Guid.NewGuid(), AccountId = accounts[11].Id, ContactId = contacts[16].Id, JobTitle = "مدیر بازرگانی",
                RelationshipType = RelationshipType.PrimaryContact, IsPrimaryContact = true, CreatedById = adminId,
                CreatedAtUtc = now.AddDays(-130) },
            new() { Id = Guid.NewGuid(), AccountId = accounts[12].Id, ContactId = contacts[17].Id, JobTitle = "مسئول خرید",
                RelationshipType = RelationshipType.Champion, Status = RelationshipStatus.Inactive,
                EndDateUtc = now.AddDays(-15), CreatedById = adminId, CreatedAtUtc = now.AddDays(-200) }
        };

        return list;
    }

    // ---------------------------------------------------------------- demo: leads

    private static List<Lead> Leads(List<User> users, List<LeadSource> sources, List<Account> accounts,
        List<Contact> contacts, DateTime now)
    {
        var jamie = users[3];
        var taylor = users[4];
        var sam = users[5];
        var adminId = users[0].Id;

        var converted = new Lead
        {
            Id = Guid.NewGuid(), FullName = "حمید آشتیانی", Type = AccountType.Corporate, CompanyName = "آسمان پارس",
            JobTitle = "مدیر تدارکات", Email = "hamid.ashtiani@asemanpars.example", Phone = "021-44120002", City = "تهران",
            LeadSourceId = sources[0].Id, Channel = "وب‌سایت", Status = LeadStatus.Converted, Qualification = LeadQualification.Hot,
            Priority = Priority.High, EstimatedValue = 3_600_000_000m, CurrencyCode = "IRR", OwnerId = jamie.Id,
            AccountId = accounts[0].Id, ContactId = contacts[0].Id, RelationshipType = RelationshipType.PrimaryContact,
            IsConverted = true, ConvertedAtUtc = now.AddDays(-40), ConvertedAccountId = accounts[0].Id,
            ConvertedContactId = contacts[0].Id,
            Notes = "پس از تبدیل، مخاطب اصلی به حساب متصل شد.", CreatedAtUtc = now.AddDays(-65), CreatedById = adminId
        };
        // Keep both sides of the conversion trace intact.
        accounts[0].ConvertedFromLeadId = converted.Id;

        var list = new List<Lead>
        {
            new() { Id = Guid.NewGuid(), FullName = "امیر رحیمی", Type = AccountType.Corporate, CompanyName = "پارس فلز",
                JobTitle = "مدیر خرید", Email = "a.rahimi@parsmetal.example", Phone = "021-55220000", City = "تهران",
                LeadSourceId = sources[3].Id, Channel = "تماس سرد", Status = LeadStatus.New, Qualification = LeadQualification.Warm,
                Priority = Priority.High, EstimatedValue = 800_000_000m, CurrencyCode = "IRR", OwnerId = jamie.Id,
                FollowUpAtUtc = now.AddDays(-2), Notes = "در بودجه سال جاری بازنگری می‌کند.",
                CreatedAtUtc = now.AddDays(-12), CreatedById = adminId },
            new() { Id = Guid.NewGuid(), FullName = "زهرا کاظمی", Type = AccountType.Individual, CompanyName = "بازرگانی آریا",
                JobTitle = "مؤسس", Email = "z.kazemi@ariagoal.example", City = "قم", LeadSourceId = sources[0].Id,
                Channel = "وب‌سایت", Status = LeadStatus.New, Priority = Priority.Medium, EstimatedValue = 45_000_000m,
                CurrencyCode = "IRR", OwnerId = taylor.Id, FollowUpAtUtc = now.AddDays(3),
                CreatedAtUtc = now.AddDays(-6), CreatedById = adminId },
            new() { Id = Guid.NewGuid(), FullName = "پیمان یوسفی", Type = AccountType.Corporate, CompanyName = "صنعت فولاد شرق",
                JobTitle = "مدیر کارخانه", Email = "p.yousefi@sharqsteel.example", Phone = "051-37700000", City = "مشهد",
                LeadSourceId = sources[2].Id, Channel = "نمایشگاه صنعتی", Status = LeadStatus.Contacted,
                Qualification = LeadQualification.Warm, Priority = Priority.High, EstimatedValue = 1_500_000_000m,
                CurrencyCode = "IRR", OwnerId = taylor.Id, FollowUpAtUtc = now.AddDays(-1),
                CreatedAtUtc = now.AddDays(-20), CreatedById = adminId },
            new() { Id = Guid.NewGuid(), FullName = "نگین جعفری", Type = AccountType.Corporate, CompanyName = "گسترش پاسارگاد",
                JobTitle = "کارشناس بازرگانی", Email = "n.jafari@pasargadgostar.example", City = "تهران",
                LeadSourceId = sources[4].Id, Channel = "لینکدین", Status = LeadStatus.Contacted,
                Qualification = LeadQualification.Cold, Priority = Priority.Medium, EstimatedValue = 32_000m,
                CurrencyCode = "USD", OwnerId = sam.Id, FollowUpAtUtc = now.AddDays(-4),
                CreatedAtUtc = now.AddDays(-18), CreatedById = adminId },
            new() { Id = Guid.NewGuid(), FullName = "سینا مرادی", Type = AccountType.Corporate, CompanyName = "راهبران داده",
                JobTitle = "مدیر فناوری", Email = "s.moradi@rahbeghan.example", City = "تهران", LeadSourceId = sources[5].Id,
                Channel = "اینستاگرام", Status = LeadStatus.Qualified, Qualification = LeadQualification.Hot,
                Priority = Priority.High, EstimatedValue = 12_500m, CurrencyCode = "USD", OwnerId = jamie.Id,
                FollowUpAtUtc = now.AddDays(2), Notes = "قادر به امضای قرارداد در این فصل.",
                CreatedAtUtc = now.AddDays(-30), CreatedById = adminId },
            new() { Id = Guid.NewGuid(), FullName = "الناز شریفی", Type = AccountType.Corporate, CompanyName = "صنایع پلاستیک نوین",
                JobTitle = "مدیر مالی", Email = "e.sharifi@novinplast.example", Phone = "026-34400000", City = "کرج",
                LeadSourceId = sources[1].Id, Channel = "ارجاع مشتری", Status = LeadStatus.Qualified,
                Qualification = LeadQualification.Warm, Priority = Priority.Medium, EstimatedValue = 900_000_000m,
                CurrencyCode = "IRR", OwnerId = taylor.Id, FollowUpAtUtc = now.AddDays(-3),
                CreatedAtUtc = now.AddDays(-25), CreatedById = adminId },
            new() { Id = Guid.NewGuid(), FullName = "وحید باقری", Type = AccountType.Corporate, CompanyName = "ماشین‌سازی البرز",
                JobTitle = "سرپرست تولید", Email = "v.bagheri@alborzmachine.example", City = "تبریز",
                LeadSourceId = sources[3].Id, Status = LeadStatus.Unqualified, Qualification = LeadQualification.Cold,
                Priority = Priority.Low, EstimatedValue = 200_000_000m, CurrencyCode = "IRR", OwnerId = sam.Id,
                Notes = "بودجه کافی برای پروژه امسال ندارد.", CreatedAtUtc = now.AddDays(-40), CreatedById = adminId },
            new() { Id = Guid.NewGuid(), FullName = "ترانه فتحی", Type = AccountType.Individual, CompanyName = "پخش دارو طب",
                JobTitle = "مدیر داروخانه", Email = "t.fathi@tabpharma.example", City = "شیراز",
                LeadSourceId = sources[6].Id, Status = LeadStatus.Unqualified, Priority = Priority.Low,
                EstimatedValue = 60_000_000m, CurrencyCode = "IRR", OwnerId = jamie.Id,
                Notes = "تیم خرید تصمیم را به سال بعد موکول کرد.", CreatedAtUtc = now.AddDays(-55), CreatedById = adminId },
            new() { Id = Guid.NewGuid(), FullName = "مهدی زارع", Type = AccountType.Corporate, CompanyName = "ساختمان‌سازان خلیج فارس",
                JobTitle = "مدیر پروژه", Email = "m.zareh@khlijfans.example", Phone = "076-33400000", City = "بندرعباس",
                LeadSourceId = sources[7].Id, Channel = "شرکای تجاری", Status = LeadStatus.New,
                Qualification = LeadQualification.Unknown, Priority = Priority.Medium, EstimatedValue = 68_000m,
                CurrencyCode = "AED", OwnerId = taylor.Id, FollowUpAtUtc = now.AddDays(5),
                CreatedAtUtc = now.AddDays(-4), CreatedById = adminId },
            converted
        };

        return list;
    }

    // ---------------------------------------------------------------- demo: pipeline

    private static DateTime FirstOfMonth(DateTime now) => new(now.Year, now.Month, 1, 10, 0, 0, DateTimeKind.Utc);

    private static List<Opportunity> Opportunities(List<User> users, List<Account> accounts, List<PipelineStage> stages,
        List<LeadSource> sources, List<Lead> leads, DateTime now)
    {
        // The dashboard reports the current calendar month, so closed deals are anchored to it
        // instead of "N days ago"; otherwise a month-start login shows an empty headline KPI.
        static DateTime MonthUtc(DateTime from, int day, int monthsBack)
        {
            var first = new DateTime(from.Year, from.Month, 1, 12, 0, 0, DateTimeKind.Utc).AddMonths(-monthsBack);
            var candidate = first.AddDays(Math.Min(Math.Max(day, 1), 28) - 1);
            return monthsBack == 0 && candidate > from ? from.AddHours(-6) : candidate;
        }

        var jamie = users[3];
        var taylor = users[4];
        var sam = users[5];
        var adminId = users[0].Id;
        var sNew = stages[0];
        var sCalled = stages[1];
        var sQualified = stages[2];
        var sNeeds = stages[3];
        var sProposal = stages[4];
        var sNegotiation = stages[5];
        var sWon = stages[6];
        var sLost = stages[7];

        var leadDeal = new Opportunity
        {
            Id = Guid.NewGuid(), Title = "سامانه مدیریت فروش — آسمان پارس", AccountId = accounts[0].Id,
            LeadId = leads[9].Id, StageId = sWon.Id, OwnerId = jamie.Id, Amount = 3_600_000_000m, CurrencyCode = "IRR",
            Probability = 100, Status = OpportunityStatus.Won, ExpectedCloseDateUtc = now.AddDays(-40),
            ClosedAtUtc = now.AddDays(-38), Priority = Priority.High,
            Description = "قرارداد سالانه پس از تبدیل سرنخ.", CreatedAtUtc = now.AddDays(-64), CreatedById = adminId
        };
        leads[9].ConvertedOpportunityId = leadDeal.Id;

        var list = new List<Opportunity>
        {
            new() { Id = Guid.NewGuid(), Title = "خرید تجهیزات اداری — آتلس استودیو", AccountId = accounts[5].Id,
                StageId = sNew.Id, OwnerId = jamie.Id, LeadSourceId = sources[5].Id, Amount = 450_000_000m,
                CurrencyCode = "IRR", Probability = 10, Status = OpportunityStatus.Open, Priority = Priority.Medium,
                ExpectedCloseDateUtc = now.AddDays(45), NextAction = "ارسال کاتالوگ محصولات", NextActionDateUtc = now.AddDays(3),
                CreatedAtUtc = now.AddDays(-8), CreatedById = adminId },
            new() { Id = Guid.NewGuid(), Title = "نصب ابزار دقیق — فیلدورک", AccountId = accounts[8].Id, StageId = sNew.Id,
                OwnerId = taylor.Id, Amount = 900_000_000m, CurrencyCode = "IRR", Probability = 10,
                Status = OpportunityStatus.Open, Priority = Priority.Low, ExpectedCloseDateUtc = now.AddDays(60),
                NextAction = "هماهنگی جلسه نیازسنجی", NextActionDateUtc = now.AddDays(5),
                CreatedAtUtc = now.AddDays(-10), CreatedById = adminId },
            new() { Id = Guid.NewGuid(), Title = "لایسنس پلتفرم تحلیل داده — نووس آنالیتیکس", AccountId = accounts[13].Id,
                StageId = sCalled.Id, OwnerId = jamie.Id, Amount = 22_000m, CurrencyCode = "USD", Probability = 20,
                Status = OpportunityStatus.Open, Priority = Priority.Medium, ExpectedCloseDateUtc = now.AddDays(38),
                NextAction = "ارسال دسترسی آزمایشی", NextActionDateUtc = now.AddDays(2), Competitors = "پلتفرم رقیب آ",
                CreatedAtUtc = now.AddDays(-15), CreatedById = adminId },
            new() { Id = Guid.NewGuid(), Title = "توسعه شبکه روشنایی — برایت‌ساید", AccountId = accounts[3].Id,
                StageId = sQualified.Id, OwnerId = sam.Id, LeadSourceId = sources[2].Id, Amount = 1_850_000_000m,
                CurrencyCode = "IRR", Probability = 40, Status = OpportunityStatus.Open, Priority = Priority.High,
                ExpectedCloseDateUtc = now.AddDays(30), NextAction = "تهیه پیش‌فاکتور", NextActionDateUtc = now.AddDays(4),
                CreatedAtUtc = now.AddDays(-22), CreatedById = adminId },
            new() { Id = Guid.NewGuid(), Title = "مشاوره سالانه مدیریت — وست‌هیون", AccountId = accounts[9].Id,
                StageId = sQualified.Id, OwnerId = sam.Id, Amount = 380_000_000m, CurrencyCode = "IRR", Probability = 40,
                Status = OpportunityStatus.Open, Priority = Priority.Low, ExpectedCloseDateUtc = now.AddDays(25),
                NextAction = "ارسال نمونه قرارداد", NextActionDateUtc = now.AddDays(6),
                CreatedAtUtc = now.AddDays(-14), CreatedById = adminId },
            new() { Id = Guid.NewGuid(), Title = "محصولات دکوراسیون — لومن دیزاین", AccountId = accounts[10].Id,
                StageId = sQualified.Id, OwnerId = jamie.Id, Amount = 30_000m, CurrencyCode = "EUR", Probability = 40,
                Status = OpportunityStatus.Open, Priority = Priority.Medium, ExpectedCloseDateUtc = now.AddDays(33),
                NextAction = "هماهنگی بازدید از نمایشگاه", NextActionDateUtc = now.AddDays(1), CreatedAtUtc = now.AddDays(-18),
                CreatedById = adminId },
            new() { Id = Guid.NewGuid(), Title = "بسته تبلیغاتی فصل — آتلس استودیو", AccountId = accounts[5].Id,
                StageId = sNeeds.Id, OwnerId = jamie.Id, Amount = 760_000_000m, CurrencyCode = "IRR", Probability = 55,
                Status = OpportunityStatus.Open, Priority = Priority.Medium,
                ExpectedCloseDateUtc = FirstOfMonth(now).AddDays(5), NextAction = "بررسی نیازهای خلاق تیم",
                NextActionDateUtc = now.AddDays(2), CreatedAtUtc = now.AddDays(-26), CreatedById = adminId },
            new() { Id = Guid.NewGuid(), Title = "تأمین سخت‌افزار شبکه — نووس آنالیتیکس", AccountId = accounts[13].Id,
                StageId = sNeeds.Id, OwnerId = sam.Id, Amount = 6_800m, CurrencyCode = "AED", Probability = 55,
                Status = OpportunityStatus.Open, Priority = Priority.High, ExpectedCloseDateUtc = now.AddDays(20),
                NextAction = "دریافت فهرست قطعات", NextActionDateUtc = now.AddDays(3), CreatedAtUtc = now.AddDays(-20),
                CreatedById = adminId },
            new() { Id = Guid.NewGuid(), Title = "پشتیبانی ناوگان — آسمان پارس", AccountId = accounts[0].Id,
                StageId = sNeeds.Id, OwnerId = jamie.Id, LeadSourceId = sources[1].Id, Amount = 2_400_000_000m,
                CurrencyCode = "IRR", Probability = 55, Status = OpportunityStatus.Open, Priority = Priority.High,
                ExpectedCloseDateUtc = now.AddDays(12), NextAction = "جلسه با واحد مهندسی", NextActionDateUtc = now,
                CreatedAtUtc = now.AddDays(-32), CreatedById = adminId },
            new() { Id = Guid.NewGuid(), Title = "تجهیزات روشنایی پارکینگ — برایت‌ساید", AccountId = accounts[3].Id,
                StageId = sProposal.Id, OwnerId = sam.Id, Amount = 1_200_000_000m, CurrencyCode = "IRR", Probability = 70,
                Status = OpportunityStatus.Open, Priority = Priority.Medium, ExpectedCloseDateUtc = now.AddDays(15),
                NextAction = "پیگیری بازخورد پیشنهاد", NextActionDateUtc = now.AddDays(1), CreatedAtUtc = now.AddDays(-35),
                CreatedById = adminId },
            new() { Id = Guid.NewGuid(), Title = "تأمین تجهیزات بیمارستانی — مریدین سلامت", AccountId = accounts[4].Id,
                StageId = sProposal.Id, OwnerId = taylor.Id, Amount = 500_000m, CurrencyCode = "EUR", Probability = 70,
                Status = OpportunityStatus.Open, Priority = Priority.High, ExpectedCloseDateUtc = now.AddDays(18),
                NextAction = "ارائه توجیه فنی", NextActionDateUtc = now.AddDays(2), Competitors = "تأمین‌کننده رقیب ب",
                CreatedAtUtc = now.AddDays(-40), CreatedById = adminId },
            new() { Id = Guid.NewGuid(), Title = "نوسازی سرورها — ورتکس گروپ", AccountId = accounts[2].Id,
                StageId = sProposal.Id, OwnerId = jamie.Id, LeadSourceId = sources[4].Id, Amount = 9_500_000_000m,
                CurrencyCode = "IRR", Probability = 70, Status = OpportunityStatus.Open, Priority = Priority.High,
                ExpectedCloseDateUtc = FirstOfMonth(now).AddDays(7), NextAction = "ارسال پیش‌فاکتور نهایی",
                NextActionDateUtc = now.AddDays(1), Competitors = "شرکت رقیب پ", CreatedAtUtc = now.AddDays(-48),
                CreatedById = adminId },
            new() { Id = Guid.NewGuid(), Title = "تأمین مواد اولیه — نوردست لب", AccountId = accounts[1].Id,
                StageId = sNegotiation.Id, OwnerId = taylor.Id, Amount = 450_000_000m, CurrencyCode = "IRR",
                Probability = 85, Status = OpportunityStatus.Open, Priority = Priority.High,
                ExpectedCloseDateUtc = now.AddDays(4), NextAction = "مذاکره شرایط پرداخت", NextActionDateUtc = now,
                CreatedAtUtc = now.AddDays(-52), CreatedById = adminId },
            new() { Id = Guid.NewGuid(), Title = "قرارداد پشتیبانی ابری — ورتکس گروپ", AccountId = accounts[2].Id,
                StageId = sNegotiation.Id, OwnerId = jamie.Id, Amount = 26_500m, CurrencyCode = "GBP", Probability = 85,
                Status = OpportunityStatus.Open, Priority = Priority.Medium, ExpectedCloseDateUtc = now.AddDays(9),
                NextAction = "بررسی آخرین تغییرات قرارداد", NextActionDateUtc = now.AddDays(1),
                CreatedAtUtc = now.AddDays(-44), CreatedById = adminId },
            new() { Id = Guid.NewGuid(), Title = "تجهیزات ایمنی پالایشگاه — سومیت انرژی", AccountId = accounts[7].Id,
                StageId = sNegotiation.Id, OwnerId = jamie.Id, Amount = 1_600_000_000m, CurrencyCode = "IRR",
                Probability = 85, Status = OpportunityStatus.Open, Priority = Priority.High,
                ExpectedCloseDateUtc = now.AddDays(7), NextAction = "تأیید گارانتی با مدیر پروژه",
                NextActionDateUtc = now.AddDays(-1), Competitors = "پیمانکار رقیب ت", CreatedAtUtc = now.AddDays(-50),
                CreatedById = adminId },
            leadDeal,
            new() { Id = Guid.NewGuid(), Title = "خرید عمده محصولات بهداشتی — نوردست لب", AccountId = accounts[1].Id,
                StageId = sWon.Id, OwnerId = taylor.Id, Amount = 21_000m, CurrencyCode = "USD", Probability = 100,
                Status = OpportunityStatus.Won, ExpectedCloseDateUtc = MonthUtc(now, 1, 0).AddDays(-3),
                ClosedAtUtc = MonthUtc(now, 4, 0),
                Priority = Priority.High, CreatedAtUtc = now.AddDays(-120), CreatedById = adminId },
            new() { Id = Guid.NewGuid(), Title = "زیرساخت ابری — کلوآر تک", AccountId = accounts[6].Id, StageId = sWon.Id,
                OwnerId = sam.Id, LeadSourceId = sources[0].Id, Amount = 145_000m, CurrencyCode = "CNY", Probability = 100,
                Status = OpportunityStatus.Won, ExpectedCloseDateUtc = MonthUtc(now, 15, 1),
                ClosedAtUtc = MonthUtc(now, 18, 1),
                Priority = Priority.Medium, CreatedAtUtc = now.AddDays(-150), CreatedById = adminId },
            new() { Id = Guid.NewGuid(), Title = "قرارداد نگهداری تاسیسات — سومیت انرژی", AccountId = accounts[7].Id,
                StageId = sWon.Id, OwnerId = jamie.Id, Amount = 9_800_000_000m, CurrencyCode = "IRR", Probability = 100,
                Status = OpportunityStatus.Won, ExpectedCloseDateUtc = MonthUtc(now, 6, 0),
                ClosedAtUtc = MonthUtc(now, 9, 0),
                Priority = Priority.High, CreatedAtUtc = now.AddDays(-160), CreatedById = adminId },
            new() { Id = Guid.NewGuid(), Title = "تأمین تجهیزات مطب — مریدین سلامت", AccountId = accounts[4].Id,
                StageId = sLost.Id, OwnerId = sam.Id, Amount = 700_000_000m, CurrencyCode = "IRR", Probability = 0,
                Status = OpportunityStatus.Lost, ExpectedCloseDateUtc = MonthUtc(now, 3, 0),
                ClosedAtUtc = MonthUtc(now, 6, 0),
                LostReason = "قیمت بالاتر از رقیب", CreatedAtUtc = now.AddDays(-70), CreatedById = adminId },
            new() { Id = Guid.NewGuid(), Title = "بسته نرم‌افزاری کشاورزی — اکور سبز", AccountId = accounts[11].Id,
                StageId = sLost.Id, OwnerId = jamie.Id, Amount = 42_000m, CurrencyCode = "AED", Probability = 0,
                Status = OpportunityStatus.Lost, ExpectedCloseDateUtc = now.AddDays(-23), ClosedAtUtc = now.AddDays(-25),
                LostReason = "تأخیر تصمیم‌گیری مشتری؛ بودجه بلوکه شد.", CreatedAtUtc = now.AddDays(-90), CreatedById = adminId },
            new() { Id = Guid.NewGuid(), Title = "تجهیزات بازرگانی — ساحل کار", AccountId = accounts[12].Id,
                StageId = sLost.Id, OwnerId = taylor.Id, Amount = 240_000_000m, CurrencyCode = "IRR", Probability = 0,
                Status = OpportunityStatus.Lost, ExpectedCloseDateUtc = now.AddDays(-43), ClosedAtUtc = now.AddDays(-45),
                LostReason = "انتقال بودجه به سال آینده", CreatedAtUtc = now.AddDays(-110), CreatedById = adminId }
        };

        return list;
    }

    private static List<OpportunityContact> OpportunityContacts(List<Opportunity> opps,
        List<AccountContactRelationship> rels, DateTime now)
    {
        // Every seat references a relationship of the SAME account as its deal,
        // and each (opportunity, contact) pair appears once (unique index).
        return
        [
            new() { Id = Guid.NewGuid(), OpportunityId = opps[8].Id, ContactId = rels[0].ContactId, RelationshipId = rels[0].Id,
                DealRole = "هماهنگ‌کننده داخلی", CreatedAtUtc = now.AddDays(-30) },
            new() { Id = Guid.NewGuid(), OpportunityId = opps[8].Id, ContactId = rels[1].ContactId, RelationshipId = rels[1].Id,
                DealRole = "تأییدکننده نهایی بودجه", IsDecisionMaker = true, CreatedAtUtc = now.AddDays(-30) },
            new() { Id = Guid.NewGuid(), OpportunityId = opps[11].Id, ContactId = rels[6].ContactId, RelationshipId = rels[6].Id,
                DealRole = "کارشناس فنی", CreatedAtUtc = now.AddDays(-45) },
            new() { Id = Guid.NewGuid(), OpportunityId = opps[11].Id, ContactId = rels[7].ContactId, RelationshipId = rels[7].Id,
                DealRole = "امضای قرارداد", IsDecisionMaker = true, CreatedAtUtc = now.AddDays(-45) },
            new() { Id = Guid.NewGuid(), OpportunityId = opps[12].Id, ContactId = rels[3].ContactId, RelationshipId = rels[3].Id,
                DealRole = "مسئول خرید", CreatedAtUtc = now.AddDays(-50) },
            new() { Id = Guid.NewGuid(), OpportunityId = opps[12].Id, ContactId = rels[4].ContactId, RelationshipId = rels[4].Id,
                DealRole = "تأیید استراتژیک", IsDecisionMaker = true, CreatedAtUtc = now.AddDays(-50) },
            new() { Id = Guid.NewGuid(), OpportunityId = opps[12].Id, ContactId = rels[5].ContactId, RelationshipId = rels[5].Id,
                DealRole = "کنترل تدارکات", IsBlocker = true, CreatedAtUtc = now.AddDays(-50) },
            new() { Id = Guid.NewGuid(), OpportunityId = opps[15].Id, ContactId = rels[0].ContactId, RelationshipId = rels[0].Id,
                DealRole = "مخاطب اجرا", CreatedAtUtc = now.AddDays(-60) },
            new() { Id = Guid.NewGuid(), OpportunityId = opps[15].Id, ContactId = rels[1].ContactId, RelationshipId = rels[1].Id,
                DealRole = "امضاکننده", IsDecisionMaker = true, CreatedAtUtc = now.AddDays(-60) },
            new() { Id = Guid.NewGuid(), OpportunityId = opps[10].Id, ContactId = rels[9].ContactId, RelationshipId = rels[9].Id,
                DealRole = "ارزیاب فنی", CreatedAtUtc = now.AddDays(-38) },
            new() { Id = Guid.NewGuid(), OpportunityId = opps[10].Id, ContactId = rels[10].ContactId, RelationshipId = rels[10].Id,
                DealRole = "تصمیم‌گیرنده خرید تجهیزات", IsDecisionMaker = true, CreatedAtUtc = now.AddDays(-38) },
            new() { Id = Guid.NewGuid(), OpportunityId = opps[9].Id, ContactId = rels[8].ContactId, RelationshipId = rels[8].Id,
                DealRole = "مدیر پروژه سمت مشتری", IsDecisionMaker = true, CreatedAtUtc = now.AddDays(-33) },
            new() { Id = Guid.NewGuid(), OpportunityId = opps[6].Id, ContactId = rels[12].ContactId, RelationshipId = rels[12].Id,
                DealRole = "هماهنگ‌کننده", CreatedAtUtc = now.AddDays(-24) },
            new() { Id = Guid.NewGuid(), OpportunityId = opps[17].Id, ContactId = rels[13].ContactId, RelationshipId = rels[13].Id,
                DealRole = "تأیید فنی", IsDecisionMaker = true, CreatedAtUtc = now.AddDays(-145) },
            new() { Id = Guid.NewGuid(), OpportunityId = opps[14].Id, ContactId = rels[14].ContactId, RelationshipId = rels[14].Id,
                DealRole = "ناظر پروژه", CreatedAtUtc = now.AddDays(-48) }
        ];
    }

    // ---------------------------------------------------------------- demo: work records

    private static List<Call> Calls(List<User> users, List<Lead> leads, List<Account> accounts, List<Contact> contacts,
        List<Opportunity> opps, DateTime now)
    {
        var jamie = users[3];
        var taylor = users[4];
        var sam = users[5];
        var adminId = users[0].Id;

        var list = new List<Call>
        {
            // Overdue planned (schedule in the past, still Planned).
            new() { Id = Guid.NewGuid(), Purpose = "پیگیری پیشنهاد قیمت — نوسازی سرورها", ScheduledAtUtc = now.AddDays(-2).AddHours(2),
                Direction = CallDirection.Outbound, Status = CallStatus.Planned, OwnerId = jamie.Id, AccountId = accounts[2].Id,
                ContactId = contacts[5].Id, OpportunityId = opps[11].Id, CreatedAtUtc = now.AddDays(-6), CreatedById = adminId },
            new() { Id = Guid.NewGuid(), Purpose = "جلسه مذاکره — خرید عمده محصولات", ScheduledAtUtc = now.AddDays(-3).AddHours(4),
                Direction = CallDirection.Outbound, Status = CallStatus.Planned, OwnerId = taylor.Id,
                AccountId = accounts[1].Id, ContactId = contacts[3].Id, OpportunityId = opps[12].Id, ReminderMinutesBefore = 30,
                CreatedAtUtc = now.AddDays(-8), CreatedById = adminId },
            new() { Id = Guid.NewGuid(), Purpose = "بررسی وضعیت سرنخ — امیر رحیمی", ScheduledAtUtc = now.AddDays(-1).AddHours(3),
                Direction = CallDirection.Outbound, Status = CallStatus.Planned, OwnerId = jamie.Id, LeadId = leads[0].Id,
                CreatedAtUtc = now.AddDays(-5), CreatedById = adminId },
            new() { Id = Guid.NewGuid(), Purpose = "هماهنگی جلسه — تجهیزات مطب", ScheduledAtUtc = now.AddDays(-4).AddHours(6),
                Direction = CallDirection.Outbound, Status = CallStatus.Planned, OwnerId = sam.Id, LeadId = leads[3].Id,
                AccountId = accounts[4].Id, CreatedAtUtc = now.AddDays(-9), CreatedById = adminId },
            // Planned today.
            new() { Id = Guid.NewGuid(), Purpose = "معرفی محصول — لومن دیزاین", ScheduledAtUtc = now.AddHours(2),
                Direction = CallDirection.Outbound, Status = CallStatus.Planned, OwnerId = jamie.Id,
                AccountId = accounts[10].Id, ContactId = contacts[15].Id, CreatedAtUtc = now.AddDays(-2), CreatedById = adminId },
            new() { Id = Guid.NewGuid(), Purpose = "پیگیری بازخورد پیشنهاد", ScheduledAtUtc = now.AddHours(4),
                Direction = CallDirection.Outbound, Status = CallStatus.Planned, OwnerId = sam.Id,
                AccountId = accounts[3].Id, ContactId = contacts[7].Id, OpportunityId = opps[9].Id,
                CreatedAtUtc = now.AddDays(-3), CreatedById = adminId },
            new() { Id = Guid.NewGuid(), Purpose = "هماهنگی پشتیبانی — سومیت انرژی", ScheduledAtUtc = now.AddHours(6),
                Direction = CallDirection.Inbound, Status = CallStatus.Planned, OwnerId = jamie.Id,
                AccountId = accounts[7].Id, ContactId = contacts[13].Id, CreatedAtUtc = now.AddDays(-2), CreatedById = adminId },
            // Planned upcoming.
            new() { Id = Guid.NewGuid(), Purpose = "ارائه توجیه فنی — مریدین سلامت", ScheduledAtUtc = now.AddDays(1).Date.AddHours(10),
                Direction = CallDirection.Outbound, Status = CallStatus.Planned, OwnerId = taylor.Id,
                AccountId = accounts[4].Id, ContactId = contacts[9].Id, OpportunityId = opps[10].Id,
                CreatedAtUtc = now.AddDays(-4), CreatedById = adminId },
            new() { Id = Guid.NewGuid(), Purpose = "جلسه فصلی — آسمان پارس", ScheduledAtUtc = now.AddDays(2).Date.AddHours(8),
                Direction = CallDirection.Outbound, Status = CallStatus.Planned, OwnerId = jamie.Id,
                AccountId = accounts[0].Id, ContactId = contacts[0].Id, OpportunityId = opps[8].Id,
                CreatedAtUtc = now.AddDays(-7), CreatedById = adminId },
            new() { Id = Guid.NewGuid(), Purpose = "پیگیری دسترسی آزمایشی — نووس", ScheduledAtUtc = now.AddDays(2).Date.AddHours(12),
                Direction = CallDirection.Outbound, Status = CallStatus.Planned, OwnerId = sam.Id,
                AccountId = accounts[13].Id, ContactId = contacts[17].Id, OpportunityId = opps[2].Id,
                CreatedAtUtc = now.AddDays(-3), CreatedById = adminId },
            new() { Id = Guid.NewGuid(), Purpose = "گفت‌وگوی نیازسنجی — برایت‌ساید", ScheduledAtUtc = now.AddDays(3).Date.AddHours(9),
                Direction = CallDirection.Outbound, Status = CallStatus.Planned, OwnerId = jamie.Id, LeadId = leads[2].Id,
                CreatedAtUtc = now.AddDays(-2), CreatedById = adminId },
            new() { Id = Guid.NewGuid(), Purpose = "هماهنگی بازدید از نمایشگاه", ScheduledAtUtc = now.AddDays(4).Date.AddHours(11),
                Direction = CallDirection.Inbound, Status = CallStatus.Planned, OwnerId = sam.Id, LeadId = leads[4].Id,
                ContactId = contacts[4].Id, CreatedAtUtc = now.AddDays(-2), CreatedById = adminId },
            new() { Id = Guid.NewGuid(), Purpose = "بازگشت تماس — درخواست مشتری", ScheduledAtUtc = now.AddDays(5).Date.AddHours(10),
                Direction = CallDirection.Outbound, Status = CallStatus.Planned, OwnerId = jamie.Id, LeadId = leads[5].Id,
                CreatedAtUtc = now.AddDays(-1), CreatedById = adminId },
            new() { Id = Guid.NewGuid(), Purpose = "مذاکره شرایط پرداخت — ورتکس", ScheduledAtUtc = now.AddDays(5).Date.AddHours(14),
                Direction = CallDirection.Outbound, Status = CallStatus.Planned, OwnerId = jamie.Id,
                AccountId = accounts[2].Id, ContactId = contacts[6].Id, OpportunityId = opps[13].Id,
                CreatedAtUtc = now.AddDays(-6), CreatedById = adminId },
            new() { Id = Guid.NewGuid(), Purpose = "پیگیری سرنخ وب‌سایت", ScheduledAtUtc = now.AddDays(6).Date.AddHours(9),
                Direction = CallDirection.Outbound, Status = CallStatus.Planned, OwnerId = taylor.Id, LeadId = leads[1].Id,
                CreatedAtUtc = now.AddDays(-1), CreatedById = adminId },
            new() { Id = Guid.NewGuid(), Purpose = "هماهنگی تحویل — اکور سبز", ScheduledAtUtc = now.AddDays(3).Date.AddHours(13),
                Direction = CallDirection.Outbound, Status = CallStatus.Planned, OwnerId = sam.Id,
                AccountId = accounts[11].Id, ContactId = contacts[16].Id, CreatedAtUtc = now.AddDays(-3), CreatedById = adminId },
            // Completed during the last two weeks; every CallOutcome appears at least once.
            new() { Id = Guid.NewGuid(), Purpose = "آشنایی با مدیر خرید — کلوآر تک", ScheduledAtUtc = now.AddDays(-1).Date.AddHours(7),
                Status = CallStatus.Completed, Outcome = CallOutcome.Connected, DurationMinutes = 18,
                Notes = "به پیشنهاد علاقه‌مند است؛ نسخه فنی خواست.", CompletedAtUtc = now.AddDays(-1).Date.AddHours(8),
                FollowUpAtUtc = now.AddDays(2).Date.AddHours(10), FollowUpNote = "ارسال مستندات فنی", ReminderSent = true,
                OwnerId = sam.Id, AccountId = accounts[6].Id, ContactId = contacts[8].Id, OpportunityId = opps[17].Id,
                CreatedAtUtc = now.AddDays(-4), CreatedById = adminId },
            new() { Id = Guid.NewGuid(), Purpose = "تماس معرفی — فیلدورک", ScheduledAtUtc = now.AddDays(-2).Date.AddHours(8),
                Status = CallStatus.Completed, Outcome = CallOutcome.NoAnswer, DurationMinutes = 1,
                Notes = "پاسخ داده نشد؛ فردا صبح دوباره تماس بگیرید.", CompletedAtUtc = now.AddDays(-2).Date.AddHours(8),
                ReminderSent = true, OwnerId = taylor.Id, AccountId = accounts[8].Id, ContactId = contacts[14].Id,
                CreatedAtUtc = now.AddDays(-5), CreatedById = adminId },
            new() { Id = Guid.NewGuid(), Purpose = "پیگیری پیش‌فاکتور — آسمان پارس", ScheduledAtUtc = now.AddDays(-3).Date.AddHours(6),
                Status = CallStatus.Completed, Outcome = CallOutcome.Voicemail, DurationMinutes = 2,
                Notes = "پیام صوتی گذاشته شد.", CompletedAtUtc = now.AddDays(-3).Date.AddHours(6), ReminderSent = true,
                OwnerId = jamie.Id, AccountId = accounts[0].Id, ContactId = contacts[0].Id, OpportunityId = opps[8].Id,
                CreatedAtUtc = now.AddDays(-6), CreatedById = adminId },
            new() { Id = Guid.NewGuid(), Purpose = "جلسه هفتگی — نوردست لب", ScheduledAtUtc = now.AddDays(-4).Date.AddHours(9),
                Status = CallStatus.Completed, Outcome = CallOutcome.Rescheduled, DurationMinutes = 6,
                Notes = "به دلیل جلسه فوری مدیرعامل، به فردا موکول شد.", CompletedAtUtc = now.AddDays(-4).Date.AddHours(9),
                FollowUpAtUtc = now.AddDays(1).Date.AddHours(13), ReminderSent = true, OwnerId = taylor.Id,
                AccountId = accounts[1].Id, ContactId = contacts[3].Id, OpportunityId = opps[12].Id,
                CreatedAtUtc = now.AddDays(-8), CreatedById = adminId },
            new() { Id = Guid.NewGuid(), Purpose = "تماس با مسئول تدارکات — مریدین سلامت",
                ScheduledAtUtc = now.AddDays(-5).Date.AddHours(7), Status = CallStatus.Completed,
                Outcome = CallOutcome.WrongPerson, DurationMinutes = 3, Notes = "فرد اشتباهی پاسخ داد؛ شماره اصلاح شد.",
                CompletedAtUtc = now.AddDays(-5).Date.AddHours(7), ReminderSent = true, OwnerId = sam.Id,
                AccountId = accounts[4].Id, ContactId = contacts[10].Id, CreatedAtUtc = now.AddDays(-9), CreatedById = adminId },
            new() { Id = Guid.NewGuid(), Purpose = "پس از نمایشگاه — برایت‌ساید", ScheduledAtUtc = now.AddDays(-6).Date.AddHours(8),
                Direction = CallDirection.Inbound, Status = CallStatus.Completed, Outcome = CallOutcome.CallbackRequested,
                DurationMinutes = 5, Notes = "مشتری درخواست بازگشت تماس برای فردا داد.",
                CompletedAtUtc = now.AddDays(-6).Date.AddHours(8), FollowUpAtUtc = now.AddDays(2).Date.AddHours(11),
                FollowUpNote = "بازگشت تماس با مدیر فروش", ReminderSent = true, OwnerId = jamie.Id, AccountId = accounts[3].Id,
                LeadId = leads[2].Id, CreatedAtUtc = now.AddDays(-10), CreatedById = adminId },
            new() { Id = Guid.NewGuid(), Purpose = "بررسی قراردادی — ورتکس گروپ", ScheduledAtUtc = now.AddDays(-7).Date.AddHours(10),
                Status = CallStatus.Completed, Outcome = CallOutcome.Connected, DurationMinutes = 25,
                Notes = "جزئیات قرارداد بررسی شد؛ انتظار بازخورد حقوقی.", CompletedAtUtc = now.AddDays(-7).Date.AddHours(10),
                ReminderSent = true, OwnerId = jamie.Id, AccountId = accounts[2].Id, ContactId = contacts[5].Id,
                OpportunityId = opps[11].Id, CreatedAtUtc = now.AddDays(-12), CreatedById = adminId },
            new() { Id = Guid.NewGuid(), Purpose = "معرفی محصول جدید — لومن دیزاین", ScheduledAtUtc = now.AddDays(-8).Date.AddHours(6),
                Status = CallStatus.Completed, Outcome = CallOutcome.NoAnswer, DurationMinutes = 1,
                CompletedAtUtc = now.AddDays(-8).Date.AddHours(6), ReminderSent = true, OwnerId = taylor.Id,
                AccountId = accounts[10].Id, ContactId = contacts[15].Id, LeadId = leads[1].Id,
                CreatedAtUtc = now.AddDays(-11), CreatedById = adminId },
            new() { Id = Guid.NewGuid(), Purpose = "پیگیری سرنخ لینکدین", ScheduledAtUtc = now.AddDays(-9).Date.AddHours(9),
                Status = CallStatus.Completed, Outcome = CallOutcome.Voicemail, DurationMinutes = 2,
                CompletedAtUtc = now.AddDays(-9).Date.AddHours(9), ReminderSent = true, OwnerId = sam.Id, LeadId = leads[8].Id,
                CreatedAtUtc = now.AddDays(-12), CreatedById = adminId },
            new() { Id = Guid.NewGuid(), Purpose = "جلسه نیازسنجی — سومیت انرژی", ScheduledAtUtc = now.AddDays(-10).Date.AddHours(7),
                Status = CallStatus.Completed, Outcome = CallOutcome.Rescheduled, DurationMinutes = 8,
                Notes = "با هماهنگی مدیر پروژه به هفته آینده منتقل شد.", CompletedAtUtc = now.AddDays(-10).Date.AddHours(7),
                FollowUpAtUtc = now.AddDays(4).Date.AddHours(9), ReminderSent = true, OwnerId = jamie.Id,
                AccountId = accounts[7].Id, ContactId = contacts[13].Id, OpportunityId = opps[14].Id,
                CreatedAtUtc = now.AddDays(-14), CreatedById = adminId },
            new() { Id = Guid.NewGuid(), Purpose = "تماس با مشتری بالقوه — نووس", ScheduledAtUtc = now.AddDays(-11).Date.AddHours(8),
                Status = CallStatus.Completed, Outcome = CallOutcome.Connected, DurationMinutes = 14,
                Notes = "نیاز اولیه ثبت شد؛ امکان همکاری وجود دارد.", CompletedAtUtc = now.AddDays(-11).Date.AddHours(8),
                ReminderSent = true, OwnerId = sam.Id, AccountId = accounts[13].Id, ContactId = contacts[17].Id,
                CreatedAtUtc = now.AddDays(-14), CreatedById = adminId },
            new() { Id = Guid.NewGuid(), Purpose = "پیگیری پیشنهاد تبلیغاتی", ScheduledAtUtc = now.AddDays(-12).Date.AddHours(11),
                Status = CallStatus.Completed, Outcome = CallOutcome.CallbackRequested, DurationMinutes = 4,
                CompletedAtUtc = now.AddDays(-12).Date.AddHours(11), FollowUpAtUtc = now.AddDays(3).Date.AddHours(10),
                ReminderSent = true, OwnerId = jamie.Id, AccountId = accounts[5].Id, ContactId = contacts[12].Id,
                OpportunityId = opps[6].Id, CreatedAtUtc = now.AddDays(-15), CreatedById = adminId },
            new() { Id = Guid.NewGuid(), Purpose = "بازگشت تماس — درخواست مشتری", ScheduledAtUtc = now.AddDays(-13).Date.AddHours(9),
                Status = CallStatus.Completed, Outcome = CallOutcome.WrongPerson, DurationMinutes = 2,
                Notes = "مخاطب تغییر کرده؛ شماره به‌روزرسانی شد.", CompletedAtUtc = now.AddDays(-13).Date.AddHours(9),
                ReminderSent = true, OwnerId = taylor.Id, LeadId = leads[7].Id, CreatedAtUtc = now.AddDays(-16),
                CreatedById = adminId },
            new() { Id = Guid.NewGuid(), Purpose = "جلسه فصلی — کلوآر تک", ScheduledAtUtc = now.AddDays(-13).Date.AddHours(13),
                Status = CallStatus.Completed, Outcome = CallOutcome.Connected, DurationMinutes = 30,
                Notes = "رضایت از خدمات؛ احتمال ارتقای قرارداد.", CompletedAtUtc = now.AddDays(-13).Date.AddHours(13),
                ReminderSent = true, OwnerId = sam.Id, AccountId = accounts[6].Id, ContactId = contacts[8].Id,
                OpportunityId = opps[17].Id, CreatedAtUtc = now.AddDays(-16), CreatedById = adminId }
        };

        // Follow-up chains: planned calls born from completed ones.
        list[11].FollowUpOfCallId = list[16].Id;
        list[15].FollowUpOfCallId = list[21].Id;
        list[7].FollowUpOfCallId = list[19].Id;

        return list;
    }

    private static List<TaskItem> TaskItems(List<User> users, List<Lead> leads, List<Account> accounts,
        List<Contact> contacts, List<Opportunity> opps, List<Call> calls, DateTime now)
    {
        var jamie = users[3];
        var taylor = users[4];
        var sam = users[5];
        var adminId = users[0].Id;

        var list = new List<TaskItem>
        {
            new() { Id = Guid.NewGuid(), Title = "آماده‌سازی پیش‌نمایش برای مریدین سلامت", Description = "اسلایدها را با داده‌های جدید به‌روز کنید.",
                DueAtUtc = now.AddDays(-3).Date.AddHours(10), Priority = Priority.High, Status = TaskItemStatus.Open,
                OwnerId = sam.Id, AccountId = accounts[4].Id, OpportunityId = opps[10].Id, CreatedAtUtc = now.AddDays(-9),
                CreatedById = adminId },
            new() { Id = Guid.NewGuid(), Title = "ارسال پروفرما — برایت‌ساید", DueAtUtc = now.AddDays(-1).Date.AddHours(9),
                Priority = Priority.Medium, Status = TaskItemStatus.Open, OwnerId = jamie.Id, AccountId = accounts[3].Id,
                OpportunityId = opps[9].Id, CreatedAtUtc = now.AddDays(-5), CreatedById = adminId },
            new() { Id = Guid.NewGuid(), Title = "پیگیری امضای قرارداد پشتیبانی", DueAtUtc = now.AddDays(-5).Date.AddHours(14),
                Priority = Priority.High, Status = TaskItemStatus.InProgress, OwnerId = jamie.Id, AccountId = accounts[0].Id,
                ContactId = contacts[1].Id, CreatedAtUtc = now.AddDays(-15), CreatedById = adminId },
            new() { Id = Guid.NewGuid(), Title = "به‌روزرسانی اطلاعات مخاطب — نوردست لب", DueAtUtc = now.AddDays(-2).Date.AddHours(12),
                Priority = Priority.Low, Status = TaskItemStatus.InProgress, OwnerId = taylor.Id, ContactId = contacts[3].Id,
                AccountId = accounts[1].Id, CreatedAtUtc = now.AddDays(-7), CreatedById = adminId },
            new() { Id = Guid.NewGuid(), Title = "ثبت نتیجه تماس امروز", DueAtUtc = now.AddDays(1).Date.AddHours(9),
                Priority = Priority.High, Status = TaskItemStatus.Open, OwnerId = sam.Id, AccountId = accounts[4].Id,
                CallId = calls[20].Id, CreatedAtUtc = now.AddDays(-1), CreatedById = adminId },
            new() { Id = Guid.NewGuid(), Title = "کیفیت‌سنجی سرنخ پارس فلز", DueAtUtc = now.AddDays(2).Date.AddHours(11),
                Priority = Priority.Medium, Status = TaskItemStatus.Open, OwnerId = jamie.Id, LeadId = leads[0].Id,
                CreatedAtUtc = now.AddDays(-2), CreatedById = adminId },
            new() { Id = Guid.NewGuid(), Title = "بررسی رقبای فیلدورک", DueAtUtc = now.AddDays(3).Date.AddHours(16),
                Priority = Priority.Low, Status = TaskItemStatus.InProgress, OwnerId = taylor.Id, AccountId = accounts[8].Id,
                CreatedAtUtc = now.AddDays(-4), CreatedById = adminId },
            new() { Id = Guid.NewGuid(), Title = "تکمیل تحلیل نیاز — سومیت انرژی", DueAtUtc = now.AddDays(4).Date.AddHours(13),
                Priority = Priority.High, Status = TaskItemStatus.Open, OwnerId = jamie.Id, AccountId = accounts[7].Id,
                OpportunityId = opps[14].Id, CreatedAtUtc = now.AddDays(-3), CreatedById = adminId },
            new() { Id = Guid.NewGuid(), Title = "آماده‌سازی جلسه ورتکس", DueAtUtc = now.AddDays(6).Date.AddHours(10),
                Priority = Priority.Medium, Status = TaskItemStatus.Open, OwnerId = jamie.Id, ContactId = contacts[6].Id,
                AccountId = accounts[2].Id, CreatedAtUtc = now.AddDays(-2), CreatedById = adminId },
            new() { Id = Guid.NewGuid(), Title = "طراحی پیشنهاد قیمت سرورها", DueAtUtc = now.AddDays(9).Date.AddHours(12),
                Priority = Priority.Low, Status = TaskItemStatus.InProgress, OwnerId = jamie.Id, AccountId = accounts[2].Id,
                OpportunityId = opps[11].Id, CreatedAtUtc = now.AddDays(-6), CreatedById = adminId },
            new() { Id = Guid.NewGuid(), Title = "بایگانی قرارداد امضاشده — آسمان پارس", DueAtUtc = now.AddDays(-4).Date.AddHours(9),
                Priority = Priority.Medium, Status = TaskItemStatus.Completed, CompletedAtUtc = now.AddDays(-2).Date.AddHours(10),
                OwnerId = jamie.Id, AccountId = accounts[0].Id, OpportunityId = opps[15].Id, CreatedAtUtc = now.AddDays(-20),
                CreatedById = adminId },
            new() { Id = Guid.NewGuid(), Title = "ارسال گزارش ماهانه — کلوآر تک", DueAtUtc = now.AddDays(-7).Date.AddHours(11),
                Priority = Priority.High, Status = TaskItemStatus.Completed, CompletedAtUtc = now.AddDays(-6).Date.AddHours(15),
                OwnerId = sam.Id, AccountId = accounts[6].Id, CreatedAtUtc = now.AddDays(-12), CreatedById = adminId },
            new() { Id = Guid.NewGuid(), Title = "به‌روزرسانی اطلاعات تماس", DueAtUtc = now.AddDays(-10).Date.AddHours(9),
                Priority = Priority.Low, Status = TaskItemStatus.Completed, CompletedAtUtc = now.AddDays(-8).Date.AddHours(13),
                OwnerId = taylor.Id, ContactId = contacts[9].Id, CreatedAtUtc = now.AddDays(-14), CreatedById = adminId },
            new() { Id = Guid.NewGuid(), Title = "هماهنگی بازدید کارخانه", Description = "بازدید لغو شد؛ مشتری به سال بعد موکول کرد.",
                DueAtUtc = now.AddDays(5).Date.AddHours(14), Priority = Priority.Low, Status = TaskItemStatus.Cancelled,
                OwnerId = taylor.Id, AccountId = accounts[8].Id, CreatedAtUtc = now.AddDays(-11), CreatedById = adminId }
        };

        return list;
    }

    private static List<Note> Notes(List<User> users, List<Lead> leads, List<Account> accounts, List<Contact> contacts,
        List<Opportunity> opps, DateTime now)
    {
        var jamie = users[3];
        var taylor = users[4];
        var sam = users[5];
        var adminId = users[0].Id;

        var list = new List<Note>
        {
            new() { Id = Guid.NewGuid(), Body = "آسمان پارس به دنبال قرارداد بلندمدت پشتیبانی است؛ مذاکره از ماه آینده آغاز می‌شود.",
                AuthorId = jamie.Id, AccountId = accounts[0].Id, IsPinned = true, CreatedAtUtc = now.AddDays(-12), CreatedById = adminId },
            new() { Id = Guid.NewGuid(), Body = "مدیرعامل نوردست لب شخصاً در جریان مذاکرات قرار دارد؛ پیشنهاد را قبل از ارسال نهایی به او نشان دهید.",
                AuthorId = taylor.Id, AccountId = accounts[1].Id, CreatedAtUtc = now.AddDays(-18), CreatedById = adminId },
            new() { Id = Guid.NewGuid(), Body = "ورتکس گروپ سقف بودجه امسال را به پروژه مهاجرت داده اختصاص داده است.",
                AuthorId = jamie.Id, AccountId = accounts[2].Id, CreatedAtUtc = now.AddDays(-9), CreatedById = adminId },
            new() { Id = Guid.NewGuid(), Body = "مریدین سلامت فقط از تأمین‌کنندگان دارای ISO 13485 خرید می‌کند؛ گواهینامه را پیوست پیشنهاد کنید.",
                AuthorId = sam.Id, AccountId = accounts[4].Id, CreatedAtUtc = now.AddDays(-21), CreatedById = adminId },
            new() { Id = Guid.NewGuid(), Body = "کلوآر تک از سرعت پاسخ‌گویی تیم رضایت دارد؛ فرصت ارتقای قرارداد وجود دارد.",
                AuthorId = sam.Id, AccountId = accounts[6].Id, IsPinned = true, CreatedAtUtc = now.AddDays(-30), CreatedById = adminId },
            new() { Id = Guid.NewGuid(), Body = "نگار احمدی روز جمعه در دسترس نیست؛ هماهنگی تماس‌ها با روزهای کاری انجام شود.",
                AuthorId = jamie.Id, ContactId = contacts[0].Id, CreatedAtUtc = now.AddDays(-7), CreatedById = adminId },
            new() { Id = Guid.NewGuid(), Body = "رضا محمدی ترجیح می‌دهد مذاکرات حضوری باشد؛ تماس تلفنی طولانی پاسخگو نیست.",
                AuthorId = jamie.Id, ContactId = contacts[1].Id, CreatedAtUtc = now.AddDays(-15), CreatedById = adminId },
            new() { Id = Guid.NewGuid(), Body = "بهروز قاسمی در انتخاب تأمین‌کننده سخت‌گیر است؛ مقایسه فنی دقیق بفرستید.",
                AuthorId = sam.Id, ContactId = contacts[8].Id, CreatedAtUtc = now.AddDays(-11), CreatedById = adminId },
            new() { Id = Guid.NewGuid(), Body = "پیش‌فاکتور سرورها ارسال شد؛ انتظار بازخورد تا پایان هفته.",
                AuthorId = jamie.Id, OpportunityId = opps[11].Id, CreatedAtUtc = now.AddDays(-5), CreatedById = adminId },
            new() { Id = Guid.NewGuid(), Body = "مشتری در مذاکره درخواست ۵٪ تخفیف حجمی کرده است؛ نیاز به تأیید مدیر فروش.",
                AuthorId = jamie.Id, OpportunityId = opps[13].Id, IsPinned = true, CreatedAtUtc = now.AddDays(-3), CreatedById = adminId },
            new() { Id = Guid.NewGuid(), Body = "راهبران داده پس از نسخه آزمایشی آماده مذاکره است؛ زمان‌بندی دمو قطعی شود.",
                AuthorId = jamie.Id, LeadId = leads[4].Id, CreatedAtUtc = now.AddDays(-6), CreatedById = adminId },
            new() { Id = Guid.NewGuid(), Body = "ماشین‌سازی البرز فعلاً خرید ندارد؛ سرنخ به فصل بعد موکول شد.",
                AuthorId = sam.Id, LeadId = leads[6].Id, CreatedAtUtc = now.AddDays(-25), CreatedById = adminId }
        };

        return list;
    }

    private static List<Reminder> Reminders(List<Call> calls, List<TaskItem> tasks, DateTime now)
    {
        var list = new List<Reminder>();

        // Derived from calls planned within the next three days.
        foreach (var call in calls.Where(c => c.Status == CallStatus.Planned && c.ScheduledAtUtc > now &&
                                              c.ScheduledAtUtc <= now.AddDays(3)))
        {
            list.Add(new Reminder
            {
                Id = Guid.NewGuid(),
                Message = $"یادآوری تماس برنامه‌ریزی‌شده: {call.Purpose}",
                UserId = call.OwnerId,
                DueAtUtc = call.ScheduledAtUtc.AddMinutes(-call.ReminderMinutesBefore),
                Channel = ReminderChannel.InApp,
                CallId = call.Id,
                LeadId = call.LeadId,
                AccountId = call.AccountId,
                ContactId = call.ContactId,
                OpportunityId = call.OpportunityId,
                CreatedAtUtc = now.AddHours(-6),
                CreatedById = call.OwnerId
            });
        }

        // Derived from open tasks due within the next four days.
        foreach (var task in tasks.Where(t => t.IsOpen && t.DueAtUtc > now && t.DueAtUtc <= now.AddDays(4)))
        {
            list.Add(new Reminder
            {
                Id = Guid.NewGuid(),
                Message = $"یادآوری کار در شرف سررسید: {task.Title}",
                UserId = task.OwnerId,
                DueAtUtc = task.DueAtUtc.AddMinutes(-30),
                Channel = ReminderChannel.InApp,
                LeadId = task.LeadId,
                AccountId = task.AccountId,
                ContactId = task.ContactId,
                OpportunityId = task.OpportunityId,
                TaskId = task.Id,
                CreatedAtUtc = now.AddHours(-6),
                CreatedById = task.OwnerId
            });
        }

        return list;
    }

    private static List<Activity> Activities(List<Account> accounts, List<Lead> leads,
        List<Opportunity> opps, List<Call> calls, List<Note> notes, List<TaskItem> tasks, DateTime now)
    {
        var list = new List<Activity>();

        foreach (var account in accounts)
        {
            list.Add(Activity.Create(ActivityType.Created, $"حساب «{account.Name}» ایجاد شد", account.CreatedAtUtc,
                account.CreatedById, accountId: account.Id));
        }

        foreach (var lead in leads)
        {
            list.Add(Activity.Create(ActivityType.Created, $"سرنخ «{lead.FullName}» ثبت شد", lead.CreatedAtUtc,
                lead.CreatedById, leadId: lead.Id, accountId: lead.AccountId));
        }

        foreach (var opportunity in opps)
        {
            var title = $"فرصت «{opportunity.Title}» ایجاد شد";
            list.Add(Activity.Create(ActivityType.Created, title, opportunity.CreatedAtUtc, opportunity.CreatedById,
                accountId: opportunity.AccountId, opportunityId: opportunity.Id,
                metadata: new { amount = opportunity.Amount, currency = opportunity.CurrencyCode }));

            if (opportunity.Status == OpportunityStatus.Won && opportunity.ClosedAtUtc is { } wonAt)
            {
                list.Add(Activity.Create(ActivityType.StatusChange, $"برد فرصت «{opportunity.Title}»", wonAt,
                    opportunity.OwnerId, accountId: opportunity.AccountId, opportunityId: opportunity.Id));
            }
            else if (opportunity.Status == OpportunityStatus.Lost && opportunity.ClosedAtUtc is { } lostAt)
            {
                list.Add(Activity.Create(ActivityType.StatusChange, $"باخت فرصت «{opportunity.Title}»", lostAt,
                    opportunity.OwnerId, accountId: opportunity.AccountId, opportunityId: opportunity.Id,
                    metadata: new { reason = opportunity.LostReason }));
            }
        }

        foreach (var call in calls.Where(c => c.Status == CallStatus.Completed && c.CompletedAtUtc is not null))
        {
            list.Add(Activity.Create(ActivityType.Call, $"تماس تکمیل شد: {call.Purpose}", call.CompletedAtUtc!.Value,
                call.OwnerId, body: call.Notes, leadId: call.LeadId, accountId: call.AccountId, contactId: call.ContactId,
                opportunityId: call.OpportunityId, callId: call.Id,
                metadata: new { outcome = call.Outcome?.ToString(), durationMinutes = call.DurationMinutes }));
        }

        foreach (var note in notes)
        {
            list.Add(Activity.Create(ActivityType.Note, "یادداشت جدید ثبت شد", note.CreatedAtUtc, note.AuthorId,
                body: note.Body.Length > 200 ? note.Body[..200] : note.Body, leadId: note.LeadId,
                accountId: note.AccountId, contactId: note.ContactId, opportunityId: note.OpportunityId, noteId: note.Id));
        }

        var convertedLead = leads.First(l => l.IsConverted && l.ConvertedAtUtc is not null);
        list.Add(Activity.Create(ActivityType.Conversion, $"سرنخ «{convertedLead.FullName}» به مشتری تبدیل شد",
            convertedLead.ConvertedAtUtc!.Value, convertedLead.CreatedById, leadId: convertedLead.Id,
            accountId: convertedLead.ConvertedAccountId, contactId: convertedLead.ConvertedContactId));

        foreach (var task in tasks.Where(t => t.Status == TaskItemStatus.Completed && t.CompletedAtUtc is not null))
        {
            list.Add(Activity.Create(ActivityType.Task, $"کار «{task.Title}» انجام شد", task.CompletedAtUtc!.Value,
                task.OwnerId, leadId: task.LeadId, accountId: task.AccountId, contactId: task.ContactId,
                opportunityId: task.OpportunityId, taskId: task.Id));
        }

        return list;
    }

    // ---------------------------------------------------------------- demo: scenarios
    //
    // Everything above is a catalogue: at least one row of every kind, so no screen opens empty. What follows is
    // a plot. Four threads that together are one week of selling — a campaign that went out and what came back,
    // a phone system with a morning in it, an integration that a customer's automation is quietly pulling from,
    // and the access rules that decide who of the three people below is allowed to see which half of it.
    // A catalogue answers «چه چیزی ذخیره می‌شود»; only a story answers «چطور کار می‌کند».

    /// <summary>Fictional sending line. It cannot authenticate anywhere on purpose.</summary>
    private const string DemoSmsLine = "50002100001";

    /// <summary>
    /// Thread one: the messages. One campaign to a buying committee — one submit action, four rows, four
    /// fates — plus a proposal that was read, an address that bounced, a carrier that refused, and a thank-you
    /// already scheduled for tomorrow. Every state a message can reach appears exactly once, and on a different
    /// record, so the history screen and the card of each person tell the same story without repeating it.
    /// </summary>
    private static void MessagingScenario(OrbitDbContext db, List<User> users, List<Account> accounts,
        List<Contact> contacts, List<Lead> leads, List<Opportunity> opps, DateTime now)
    {
        db.MessagingSettings.Add(new MessagingSettings
        {
            Id = 1,
            SmsEnabled = true,
            SmsBaseUrl = MessagingSettings.DefaultSmsBaseUrl,
            // Placeholders that cannot authenticate: the demo never dials a provider, and while IS_DEMO is on the
            // dispatch and status workers are not even registered. The composer still has to look configured,
            // otherwise there is nothing to show on the messaging screens.
            SmsApiKey = "demo-placeholder-key",
            SmsLineNumber = DemoSmsLine,
            EmailEnabled = true,
            EmailBaseUrl = MessagingSettings.DefaultEmailBaseUrl,
            EmailApiKey = "re_demo_placeholder",
            EmailFrom = "اوربیت <demo@orbit.example>",
            EmailReplyTo = "demo@orbit.example",
            EmailWebhookId = "wh_demo_orbit_email",
            EmailWebhookSecret = "whsec_demo_placeholder",
            EmailWebhookUrl = "https://demo.orbit.example/api/messaging/email-webhook",
            PublicBaseUrl = "https://demo.orbit.example",
            LastSmsStatusAtUtc = now.AddMinutes(-7),
            UpdatedAtUtc = now
        });

        var jamie = users[3];
        var taylor = users[4];
        var sam = users[5];

        // Times are stored in UTC; the hours below are Tehran mornings, because that is when a rep actually
        // sends. A timeline that only ever shows midnight looks machine-made.
        var campaignAt = now.AddDays(-2).Date.AddHours(7);      // ۱۰:۳۰ تهران
        var proposalAt = now.AddDays(-1).Date.AddHours(6);      // ۰۹:۳۰ تهران

        static string Mobile(Contact contact) => "+98" + (contact.Mobile ?? "9120000000").TrimStart('0');

        var committee = Guid.NewGuid();
        var proposal = Guid.NewGuid();

        // ---- کمپین: یک ارسال به کمیته خرید آسمان پارس، سه سرنوشت
        var toNegar = Send(Sms(contacts[0], committee,
            "نگار خانم سلام، پیش‌فاکتور پشتیبانی ناوگان ارسال شد. مبلغ و مدت قرارداد در فایل هست؛ " +
            "تا پایان هفته برای بازخورد تماس می‌گیرم. — جیمی",
            MessageState.Delivered, jamie, campaignAt, accountId: accounts[0].Id, opportunityId: opps[8].Id,
            providerId: "34881024", code: 1, stateName: "رسیده به گوشی", cost: 4_800m));

        var toReza = Send(Sms(contacts[1], committee,
            "جناب محمدی، پیش‌فاکتور پشتیبانی ناوگان به ایمیل شما هم ارسال شد. برای هماهنگی جلسه امروز در خدمتم.",
            MessageState.Delivered, jamie, campaignAt.AddMinutes(4), accountId: accounts[0].Id,
            opportunityId: opps[8].Id, providerId: "34881025", code: 1, stateName: "رسیده به گوشی", cost: 4_800m));

        // Still inside the operator window: sms.ir accepted it, the handset has not answered yet.
        var toSara = Send(Sms(contacts[2], committee,
            "سرپرست گرامی، ارسال پیش‌فاکتور پشتیبانی — آسمان پارس. در صورت نیاز به توضیح فنی تماس بگیرید.",
            MessageState.Pending, jamie, campaignAt.AddMinutes(9), accountId: accounts[0].Id,
            opportunityId: opps[8].Id, providerId: "34881026", code: 3, stateName: "در حال ارسال به اپراتور",
            cost: 4_800m));

        // A second campaign the same week, another account, and the one number the carrier refuses. The card
        // has to say «مسدود اپراتور» rather than pretending the bulk call reported success.
        var toMaryam = Send(Sms(contacts[3], Guid.NewGuid(),
            "همکار محترم، پیشنهاد همکاری این فصل را برای شما ارسال کرده‌ایم.",
            MessageState.Undeliverable, taylor, now.AddDays(-3).Date.AddHours(7), accountId: accounts[1].Id,
            providerId: "34881031", code: 7, stateName: "مسدود اپراتور",
            error: "شماره در لیست سیاه اپراتور است.", errorCode: "2004"));

        // ---- پیشنهاد: همان کمیته، این بار ایمیل، و باز شده در گوشی دوم
        var proposalEmail = Send(Email(contacts[0], "پیش‌فاکتور پشتیبانی ناوگان — آسمان پارس", proposal,
            "نگار خانم،\n\nپیوست پیش‌فاکتور دوره پشتیبانی ناوگان است: ۱۲ ماه خدمات، شامل بازدیدهای دوره‌ای " +
            "و پشتیبانی تلفنی در ساعات اداری.\n\nبا احترام\nجیمی ریورا",
            "<p>نگار خانم،</p><p>پیش‌فاکتور دوره پشتیبانی ناوگان به پیوست ارسال شد: <strong>۱۲ ماه خدمات</strong>، " +
            "شامل بازدیدهای دوره‌ای و پشتیبانی تلفنی در ساعات اداری.</p><p>با احترام،<br>جیمی ریورا</p>",
            MessageState.Opened, jamie, proposalAt, accountId: accounts[0].Id, opportunityId: opps[8].Id,
            providerId: "eml_9f31c0a7"));

        // Accepted by the provider, nothing back yet: Resend has no status API, so this row stays Submitted
        // until its webhook arrives. Exactly the state that makes the webhook worth having.
        var trialEmail = Send(Email(contacts[6], "پیش‌فاکتور نوسازی سرورها — ورتکس گروپ", Guid.NewGuid(),
            "جناب رستمی، پیش‌فاکتور نوسازی سرورها به پیوست. اجرای مرحله‌ای را در فایل توضیح داده‌ام.",
            null, MessageState.Submitted, jamie, now.AddHours(-5), accountId: accounts[2].Id,
            opportunityId: opps[11].Id, providerId: "eml_4be71d02"));

        // A hard bounce: the mailbox moved, and the card has to say so instead of pretending it was delivered.
        var bounceEmail = Send(Email(contacts[8], "گزارش ماهانه عملکرد — کلوآر تک", Guid.NewGuid(),
            "بهروز جان، گزارش ماه گذشته به پیوست. سه مورد از شاخص‌ها نسبت به فصل قبل بهتر شده است.",
            null, MessageState.Undeliverable, sam, now.AddDays(-4).Date.AddHours(8), accountId: accounts[6].Id,
            providerId: "eml_10cd93fe", error: "550 5.1.1 Address not found", eventName: "email.bounced"));

        // ---- فردا، از پیش رزرو شده: امشب نوشته شده، سرویس فردا صبح ارسال می‌کند
        var reminder = Send(Sms(contacts[13], Guid.NewGuid(),
            "سرکار خانم سلطانی، یادآوری جلسه بازدید از تجهیزات ایمنی — فردا ساعت ۱۰ صبح. سومیت انرژی",
            MessageState.Scheduled, jamie, now.AddHours(-1), accountId: accounts[7].Id, opportunityId: opps[14].Id,
            providerBatch: "pack_77120",
            scheduledAtUtc: now.AddDays(1).Date.AddHours(6).AddMinutes(30)));

        // A message to a lead that has no contact record yet — the thread lives on the lead card only.
        var leadSms = Send(SmsToLead(leads[4], "+989123004455", Guid.NewGuid(),
            "سلام سینا جان، زمان دموی سامانه راهبران داده را قطعی کردیم. جزئیات را ایمیل می‌کنم.",
            MessageState.Delivered, jamie, now.AddHours(-3), providerId: "34881440", code: 1,
            stateName: "رسیده به گوشی", cost: 4_800m));

        // سه تلاش، هیچ‌کدام به سرویس نرسید: زمان‌بندی درخواست. چیزی که صف ارسال واقعاً تولید می‌کند.
        var failedSms = Send(Sms(contacts[12], Guid.NewGuid(),
            "آرش جان، فایل پیشنهاد بسته تبلیغاتی آماده است؛ امروز ارسال می‌کنم.",
            MessageState.Failed, jamie, now.AddHours(-6), accountId: accounts[5].Id, attempts: 3,
            error: "سرویس پیامک در سه تلاش پاسخ نداد (خطای شبکه).", errorCode: "network"));

        // لغوشده: زمان‌بندی‌شد و پیش از رسیدن به نوبت پس گرفته شد. بدون این ردیف، صفحه تاریخچه هیچ‌وقت
        // «لغو شد» را نشان نمی‌دهد.
        var cancelledEmail = Send(Email(contacts[15], "پیشنهاد همکاری — لومن دیزاین", Guid.NewGuid(),
            "سرکار خانم امینی، پیش‌نویس پیشنهاد همکاری برای بررسی شما.",
            null, MessageState.Cancelled, jamie, now.AddHours(-8), accountId: accounts[10].Id,
            providerBatch: "pack_cancelled_1", eventName: "email.cancelled",
            scheduledAtUtc: now.AddDays(2).Date.AddHours(5)));

        // The trail behind each row. This is the part a provider API cannot show afterwards, and the reason the
        // events table exists: «تحویل نشد» is the answer, the sequence below is the explanation.
        Event(toNegar, MessageEventSource.Dispatch, MessageState.Submitted, "submitted",
            "بسته به سرویس ارسال شد؛ شناسه پیام ۳۴۸۸۱۰۲۴.", toNegar.CreatedAtUtc);
        Event(toNegar, MessageEventSource.SmsStatus, MessageState.Delivered, "Delivered to handset",
            "رسیده به گوشی — گزارش اپراتور.", toNegar.CreatedAtUtc.AddMinutes(41), 1);

        Event(toReza, MessageEventSource.Dispatch, MessageState.Submitted, "submitted",
            "بسته به سرویس ارسال شد؛ شناسه پیام ۳۴۸۸۱۰۲۵.", toReza.CreatedAtUtc);
        Event(toReza, MessageEventSource.SmsStatus, MessageState.Delivered, "Delivered to handset",
            "رسیده به گوشی — گزارش اپراتور.", toReza.CreatedAtUtc.AddMinutes(52), 1);

        Event(toSara, MessageEventSource.Dispatch, MessageState.Submitted, "submitted",
            "بسته به سرویس ارسال شد؛ منتظر گزارش اپراتور.", toSara.CreatedAtUtc);
        Event(toSara, MessageEventSource.SmsStatus, MessageState.Pending, "Sending",
            "اپراتور هنوز گزارش نهایی را نفرستاده.", toSara.CreatedAtUtc.AddMinutes(18), 3);

        Event(toMaryam, MessageEventSource.Dispatch, MessageState.Submitted, "submitted",
            "ارسال به سرویس پیامک سپاری شد.", toMaryam.CreatedAtUtc);
        Event(toMaryam, MessageEventSource.SmsStatus, MessageState.Undeliverable, "Blacklist",
            "شماره در لیست سیاه است؛ ارسال از سمت اپراتور مسدود شد.", toMaryam.CreatedAtUtc.AddMinutes(6), 7);

        Event(proposalEmail, MessageEventSource.Dispatch, MessageState.Submitted, "email.queued",
            "سرویس ایمیل پیام را پذیرفت.", proposalEmail.CreatedAtUtc);
        Event(proposalEmail, MessageEventSource.EmailWebhook, MessageState.Delivered, "email.delivered",
            "به صندوق دریافت تحویل شد.", proposalEmail.CreatedAtUtc.AddMinutes(46),
            dedup: "evt_demo_delivered_1");
        Event(proposalEmail, MessageEventSource.EmailWebhook, MessageState.Opened, "email.opened",
            "دریافت‌کننده ایمیل را باز کرد.", proposalEmail.CreatedAtUtc.AddHours(27),
            dedup: "evt_demo_opened_1");

        Event(trialEmail, MessageEventSource.Dispatch, MessageState.Submitted, "email.queued",
            "سرویس ایمیل پیام را پذیرفت؛ در انتظار رویداد وب‌هوک.", trialEmail.CreatedAtUtc);

        Event(bounceEmail, MessageEventSource.Dispatch, MessageState.Submitted, "email.queued",
            "سرویس ایمیل پیام را پذیرفت.", bounceEmail.CreatedAtUtc);
        Event(bounceEmail, MessageEventSource.EmailWebhook, MessageState.Undeliverable, "email.bounced",
            "صندوق دریافت وجود ندارد (550 5.1.1)؛ ایمیل برگشت خورد.", bounceEmail.CreatedAtUtc.AddMinutes(9),
            dedup: "evt_demo_bounced_1");

        Event(reminder, MessageEventSource.Dispatch, MessageState.Scheduled, "scheduled",
            "ارسال برای فردا ساعت ۱۰ صبح زمان‌بندی شد؛ شناسه بسته pack_77120.", reminder.CreatedAtUtc);

        Event(leadSms, MessageEventSource.Dispatch, MessageState.Submitted, "submitted",
            "بسته به سرویس ارسال شد؛ شناسه پیام ۳۴۸۸۱۴۴۰.", leadSms.CreatedAtUtc);
        Event(leadSms, MessageEventSource.SmsStatus, MessageState.Delivered, "Delivered to handset",
            "رسیده به گوشی — گزارش اپراتور.", leadSms.CreatedAtUtc.AddMinutes(37), 1);

        Event(failedSms, MessageEventSource.Dispatch, MessageState.Failed, "request-timeout",
            "تلاش ۱ از ۳: سرویس پیامک پاسخ نداد.", failedSms.CreatedAtUtc.AddMinutes(1));
        Event(failedSms, MessageEventSource.Dispatch, MessageState.Failed, "request-timeout",
            "تلاش ۲ از ۳: همان خطا، صف ارسال دوباره امتحان می‌کند.", failedSms.CreatedAtUtc.AddMinutes(6));
        Event(failedSms, MessageEventSource.Dispatch, MessageState.Failed, "request-timeout",
            "تلاش ۳ از ۳: ناموفق — پیام به وضعیت «ناموفق» رفت.", failedSms.CreatedAtUtc.AddMinutes(14));

        Event(cancelledEmail, MessageEventSource.Dispatch, MessageState.Scheduled, "email.scheduled",
            "ایمیل برای ارسال فردا زمان‌بندی شد.", cancelledEmail.CreatedAtUtc);
        Event(cancelledEmail, MessageEventSource.Manual, MessageState.Cancelled, "email.cancelled",
            "کارشناس پیش از ارسال از صفحه لغو کرد.", cancelledEmail.CreatedAtUtc.AddMinutes(22));

        OutboundMessage Sms(Contact to, Guid batch, string body, MessageState state, User owner, DateTime at,
            Guid? accountId = null, Guid? opportunityId = null, string? providerId = null,
            string? providerBatch = null, int? code = null, string? stateName = null, decimal? cost = null,
            string? error = null, string? errorCode = null, DateTime? scheduledAtUtc = null, int attempts = 1)
            => Build(MessageChannel.Sms, Mobile(to), to.FullName, batch, body, state, owner, at,
                accountId: accountId, contactId: to.Id, opportunityId: opportunityId, providerId: providerId,
                providerBatch: providerBatch, code: code, stateName: stateName, cost: cost, error: error,
                errorCode: errorCode, scheduledAtUtc: scheduledAtUtc, attempts: attempts);

        // A message to someone who is still only a lead: no contact row, so the thread hangs on the lead.
        OutboundMessage SmsToLead(Lead to, string mobile, Guid batch, string body, MessageState state, User owner,
            DateTime at, string? providerId = null, int? code = null, string? stateName = null, decimal? cost = null)
            => Build(MessageChannel.Sms, mobile, to.FullName, batch, body, state, owner, at, leadId: to.Id,
                providerId: providerId, code: code, stateName: stateName, cost: cost);

        OutboundMessage Email(Contact to, string subject, Guid batch, string body, string? html,
            MessageState state, User owner, DateTime at, Guid? accountId = null, Guid? opportunityId = null,
            string? providerId = null, string? providerBatch = null, string? error = null,
            string? eventName = null, DateTime? scheduledAtUtc = null)
            => Build(MessageChannel.Email, to.Email ?? string.Empty, to.FullName, batch, body, state, owner, at,
                subject: subject, html: html, accountId: accountId, contactId: to.Id, opportunityId: opportunityId,
                providerId: providerId, providerBatch: providerBatch,
                stateName: eventName is null ? null : state.ToString(), error: error,
                errorCode: error is null ? null : "bounce", scheduledAtUtc: scheduledAtUtc);

        // The single place a row is shaped, so a seeded message and one the dispatch worker writes really are
        // the same record: same derived timestamps, same sender capture, same retry bookkeeping.
        OutboundMessage Build(MessageChannel channel, string recipient, string toName, Guid batch, string body,
            MessageState state, User owner, DateTime at, string? subject = null, string? html = null,
            Guid? accountId = null, Guid? contactId = null, Guid? leadId = null, Guid? opportunityId = null,
            string? providerId = null, string? providerBatch = null, int? code = null, string? stateName = null,
            decimal? cost = null, string? error = null, string? errorCode = null, DateTime? scheduledAtUtc = null,
            int attempts = 1)
        {
            var reached = state is MessageState.Delivered or MessageState.Opened;
            var notSent = state is MessageState.Queued or MessageState.Scheduled or MessageState.Cancelled;

            return new OutboundMessage
            {
                BatchId = batch,
                Channel = channel,
                State = state,
                Recipient = recipient,
                RecipientName = toName,
                Subject = subject,
                Body = body,
                Html = html,
                // Captured per row rather than read back from settings, because the line and the sender are
                // things an administrator changes underneath already-sent messages.
                Sender = channel == MessageChannel.Sms ? DemoSmsLine : "اوربیت <demo@orbit.example>",
                ProviderMessageId = providerId,
                ProviderBatchId = providerBatch ?? (providerId is null ? null : "pack_" + providerId),
                ProviderStateCode = code,
                ProviderStateName = stateName,
                Cost = cost,
                ScheduledAtUtc = scheduledAtUtc,
                CreatedAtUtc = at,
                SubmittedAtUtc = notSent ? null : at,
                DeliveredAtUtc = reached ? at.AddMinutes(channel == MessageChannel.Sms ? 41 : 46) : null,
                UpdatedAtUtc = reached
                    ? at.AddMinutes(channel == MessageChannel.Sms ? 41 : 46)
                    : at.AddMinutes(channel == MessageChannel.Sms ? 45 : 60),
                Attempts = attempts,
                NextAttemptAtUtc = at,
                LastError = error,
                LastErrorCode = errorCode,
                LeadId = leadId,
                AccountId = accountId,
                ContactId = contactId,
                OpportunityId = opportunityId,
                OwnerId = owner.Id,
                CreatedById = owner.Id
            };
        }

        void Event(OutboundMessage message, MessageEventSource source, MessageState state, string name,
            string detail, DateTime at, int? code = null, string? dedup = null) =>
            db.OutboundMessageEvents.Add(new OutboundMessageEvent
            {
                MessageId = message.Id,
                Source = source,
                State = state,
                EventName = name,
                ProviderStateCode = code,
                Detail = detail,
                OccurredAtUtc = at,
                ReceivedAtUtc = at,
                DedupKey = dedup,
                Payload = $"{{\"messageId\":\"{message.ProviderMessageId}\",\"event\":\"{name}\"}}"
            });

        OutboundMessage Send(OutboundMessage message)
        {
            // One timeline entry per message, rewritten as the state moves — the same rule MessagingStore
            // follows, so a seeded card and a card built by a real send are indistinguishable.
            var label = MessageStates.Label(message.State);
            var kind = message.Channel == MessageChannel.Sms ? "پیامک" : "ایمیل";
            var activity = Activity.Create(
                message.Channel == MessageChannel.Sms ? ActivityType.Sms : ActivityType.Email,
                $"{kind} {message.RecipientName} — {label}",
                message.CreatedAtUtc, message.OwnerId, message.Body,
                leadId: message.LeadId, accountId: message.AccountId, contactId: message.ContactId,
                opportunityId: message.OpportunityId,
                metadata: new
                {
                    messageId = message.Id, batchId = message.BatchId, channel = message.Channel.ToString(),
                    state = message.State.ToString(), stateLabel = label, recipient = message.Recipient,
                    providerMessageId = message.ProviderMessageId, providerState = message.ProviderStateName,
                    deliveredAtUtc = message.DeliveredAtUtc
                });

            db.Activities.Add(activity);
            message.ActivityId = activity.Id;
            db.OutboundMessages.Add(message);
            return message;
        }
    }

    /// <summary>
    /// Thread two: the phone system. One answered morning — an inbound call that screen-popped the right
    /// contact, became a CRM call, and came back with a written summary; a call nobody recognised; an
    /// extension-only match; a duplicate webhook the dedupe key swallowed; and a click-to-call that failed.
    /// The rows are written exactly as <c>TelefonchyWriter</c> would write them, so a seeded card and a card
    /// built by a real call cannot be told apart.
    /// </summary>
    private static void TelefonchyScenario(OrbitDbContext db, List<User> users, List<Account> accounts,
        List<Contact> contacts, List<Lead> leads, List<Opportunity> opps, DateTime now)
    {
        const string Service = "orbit-tehran-sales";
        var jamie = users[3];
        var taylor = users[4];
        var sam = users[5];
        var admin = users[0];

        db.TelefonchySettings.Add(new TelefonchySettings
        {
            Id = 1,
            Enabled = true,
            BaseUrl = TelefonchySettings.DefaultBaseUrl,
            // A placeholder token that cannot authenticate. While IS_DEMO is on the sync worker is not even
            // registered, and the screen still needs to look like a configured integration.
            Token = "demo-placeholder-webservice-token",
            ServiceId = Service,
            WebhookSecret = "demosecret0000000000000000000000",
            TimeZoneId = "Asia/Tehran",
            AutoLogCalls = true,
            AutoMatchByPhone = true,
            AutoAnalysis = true,
            // Deliberately off, and the reason matters: downloading audio needs a file on disk, and the demo
            // has none. A row claiming «Stored» would offer a player that answers with an error.
            FetchRecordings = false,
            DefaultOwnerId = admin.Id,
            SyncIntervalMinutes = 10,
            LastCallSyncAtUtc = now.AddMinutes(-6),
            LastOperatorSyncAtUtc = now.AddMinutes(-41),
            LastWebhookAtUtc = now.AddMinutes(-23),
            UpdatedAtUtc = now
        });

        db.TelefonchyLines.AddRange(
            new TelefonchyLine { ServiceId = Service, Number = "02191002233", TrunkId = "trunk-1", CreditValue = 482_000,
                CreditExpiresAt = "۱۴۰۵/۱۰/۰۷ ۱۱:۳۰", RefreshedAtUtc = now.AddMinutes(-41) },
            new TelefonchyLine { ServiceId = Service, Number = "02188770044", TrunkId = "trunk-2", CreditValue = 63_500,
                CreditExpiresAt = "۱۴۰۴/۱۲/۲۲ ۲۰:۰۰", RefreshedAtUtc = now.AddMinutes(-41) },
            new TelefonchyLine { ServiceId = Service, Number = "09120001122", TrunkId = "trunk-3",
                RefreshedAtUtc = now.AddMinutes(-41) });

        db.TelefonchyExtensions.AddRange(
            new TelefonchyExtension { ServiceId = Service, Number = "100", Name = "الکس مورگان", UserId = users[1].Id,
                RefreshedAtUtc = now.AddMinutes(-41) },
            new TelefonchyExtension { ServiceId = Service, Number = "101", Name = "جیمی ریورا", UserId = jamie.Id,
                RefreshedAtUtc = now.AddMinutes(-41) },
            new TelefonchyExtension { ServiceId = Service, Number = "102", Name = "تیلور بروکس", UserId = taylor.Id,
                RefreshedAtUtc = now.AddMinutes(-41) },
            new TelefonchyExtension { ServiceId = Service, Number = "103", Name = "سم ویلسون", UserId = sam.Id,
                RefreshedAtUtc = now.AddMinutes(-41) });

        db.TelefonchyOperators.AddRange(
            new TelefonchyOperator { ServiceId = Service, Exten = "100", Name = "الکس مورگان", State = "Idle",
                StateLabel = "Idle", IsOnline = true, StateChangedAtUtc = now.AddMinutes(-12),
                RefreshedAtUtc = now.AddMinutes(-41) },
            new TelefonchyOperator { ServiceId = Service, Exten = "101", Name = "جیمی ریورا", State = "InUse",
                StateLabel = "In use", IsOnline = true, StateChangedAtUtc = now.AddMinutes(-3),
                RefreshedAtUtc = now.AddMinutes(-41) },
            new TelefonchyOperator { ServiceId = Service, Exten = "102", Name = "تیلور بروکس", State = "Pause",
                StateLabel = "On break", IsOnline = true, StateChangedAtUtc = now.AddMinutes(-27),
                RefreshedAtUtc = now.AddMinutes(-41) },
            new TelefonchyOperator { ServiceId = Service, Exten = "103", Name = "سم ویلسون", State = "Unavailable",
                StateLabel = "Logged out", IsOnline = false, StateChangedAtUtc = now.AddHours(-3),
                RefreshedAtUtc = now.AddMinutes(-41) });

        // ---- the call that carried the whole story: incoming, answered, recognised, summarised
        var negar = contacts[0];
        var answeredAt = now.AddHours(-3);

        var mainCall = new TelefonchyCall
        {
            Cuid = "cuid-demo-0001", RowId = "48210", ObjectId = "obj-demo-01", ServiceId = Service,
            ServerNode = "node-1", DirectionRaw = "incoming", StatusRaw = "ANSWERED",
            SourceNumber = negar.Mobile, DestNumber = "02191002233", TrunkNumber = "02191002233", TrunkId = "trunk-1",
            ExtenNumber = "101", ExtenName = "جیمی ریورا", WaitSeconds = 12, TalkSeconds = 428,
            RingAtUtc = answeredAt.AddSeconds(-19), StartedAtUtc = answeredAt,
            EndedAtUtc = answeredAt.AddSeconds(428), SourceContactName = negar.FullName,
            FileName = string.Empty, Origin = TelefonchyCallOrigin.Webhook, ReceivedAtUtc = answeredAt.AddSeconds(431),
            UpdatedAtUtc = answeredAt.AddSeconds(431),
            MatchState = TelefonchyMatchState.MatchedByPhone, MatchedAtUtc = answeredAt.AddSeconds(431),
            OwnerId = jamie.Id, AccountId = accounts[0].Id, ContactId = negar.Id, OpportunityId = opps[8].Id,
            RecordingState = TelefonchyRecordingState.NotAvailable,
            AnalysisState = TelefonchyAnalysisState.Completed, AnalysisStatusRaw = "done", AnalysisProgress = 100,
            AnalysisSummary = "مشتری وضعیت پیش‌فاکتور پشتیبانی ناوگان را پرسید و مدت قرارداد را ۱۲ ماه تأیید کرد؛ " +
                              "خواهان بازدید فنی در هفته آینده شد.",
            AnalysisOutcome = "جلسه بازدید فنی برای هفته آینده هماهنگ شد؛ پیش‌فاکتور نهایی تا پایان هفته ارسال می‌شود.",
            AnalysisSentiment = "مثبت",
            AnalysisRequestedAtUtc = answeredAt.AddMinutes(2), AnalysisCompletedAtUtc = answeredAt.AddMinutes(9)
        };
        mainCall.RawJson = ProviderPayload(mainCall.Cuid, "incoming", "ANSWERED", negar.Mobile, "02191002233",
            "101", 12, 428);
        db.TelefonchyCalls.Add(mainCall);

        var logged = LogCall(mainCall, "پیش‌فاکتور را دریافت کردند؛ سؤال اصلی درباره پوشش قطعات بود.");

        // The summary also lands on the record as a note, keyed by Cuid — the same rule ApplyAnalysisToCall
        // follows, so the card shows it without anyone opening the phone screen.
        var analysisSection = string.Join('\n',
            Orbit.Application.Dtos.CallAnalysisText.Marker,
            $"خلاصه: {mainCall.AnalysisSummary}",
            $"پیامد: {mainCall.AnalysisOutcome}",
            $"لحن: {mainCall.AnalysisSentiment}");
        logged.Notes = $"{logged.Notes}\n\n{analysisSection}";

        var analysisNote = new Note
        {
            Id = Guid.NewGuid(), Body = $"تحلیل تماس {mainCall.Cuid}\n{analysisSection}", AuthorId = jamie.Id,
            AccountId = accounts[0].Id, ContactId = negar.Id, OpportunityId = opps[8].Id,
            CreatedAtUtc = mainCall.AnalysisCompletedAtUtc!.Value, CreatedById = jamie.Id
        };
        db.Notes.Add(analysisNote);
        db.Activities.Add(Activity.Create(ActivityType.Note, "خلاصهٔ هوشمند تماس ثبت شد",
            mainCall.AnalysisCompletedAtUtc!.Value, jamie.Id, analysisSection, accountId: accounts[0].Id,
            contactId: negar.Id, opportunityId: opps[8].Id, callId: logged.Id, noteId: analysisNote.Id,
            metadata: new { source = "telefonchy", cuid = mainCall.Cuid }));

        // ---- a call the rep made from the deal card
        var outbound = new TelefonchyCall
        {
            Cuid = "cuid-demo-0002", RowId = "48244", ServiceId = Service, DirectionRaw = "outgoing",
            StatusRaw = "ANSWERED", SourceNumber = "02191002233", DestNumber = contacts[6].Mobile,
            DestContactName = contacts[6].FullName, TrunkId = "trunk-1", ExtenNumber = "101",
            ExtenName = "جیمی ریورا", WaitSeconds = 3, TalkSeconds = 196,
            RingAtUtc = now.AddDays(-1).Date.AddHours(8), StartedAtUtc = now.AddDays(-1).Date.AddHours(8).AddSeconds(3),
            EndedAtUtc = now.AddDays(-1).Date.AddHours(8).AddSeconds(199),
            Origin = TelefonchyCallOrigin.Api, ReceivedAtUtc = now.AddDays(-1).Date.AddHours(9),
            UpdatedAtUtc = now.AddDays(-1).Date.AddHours(9),
            MatchState = TelefonchyMatchState.MatchedByPhone, MatchedAtUtc = now.AddDays(-1).Date.AddHours(9),
            OwnerId = jamie.Id, AccountId = accounts[2].Id, ContactId = contacts[6].Id, OpportunityId = opps[11].Id,
            RecordingState = TelefonchyRecordingState.NotAvailable,
            AnalysisState = TelefonchyAnalysisState.Requested, AnalysisStatusRaw = "queued",
            AnalysisRequestedAtUtc = now.AddDays(-1).Date.AddHours(9).AddMinutes(2)
        };
        outbound.RawJson = ProviderPayload(outbound.Cuid, "outgoing", "ANSWERED", "02191002233",
            contacts[6].Mobile, "101", 3, 196);
        db.TelefonchyCalls.Add(outbound);
        LogCall(outbound, null);

        // ---- nobody in the CRM owns this number: the row waits in the phone history, unlogged
        var stranger = new TelefonchyCall
        {
            Cuid = "cuid-demo-0003", RowId = "48261", ServiceId = Service, DirectionRaw = "incoming",
            StatusRaw = "NO ANSWER", SourceNumber = "09351122334", DestNumber = "02191002233", ExtenNumber = "103",
            WaitSeconds = 22, TalkSeconds = 0, RingAtUtc = now.AddHours(-5),
            EndedAtUtc = now.AddHours(-5).AddSeconds(25), Origin = TelefonchyCallOrigin.Webhook,
            ReceivedAtUtc = now.AddHours(-5).AddSeconds(26), UpdatedAtUtc = now.AddHours(-5).AddSeconds(26),
            MatchState = TelefonchyMatchState.MatchedByExtension, MatchedAtUtc = now.AddHours(-5).AddSeconds(26),
            // The extension answered, so the rep owns the row even though no customer does.
            OwnerId = sam.Id, RecordingState = TelefonchyRecordingState.None
        };
        stranger.RawJson = ProviderPayload(stranger.Cuid, "incoming", "NO ANSWER", "09351122334", "02191002233",
            "103", 22, 0);
        db.TelefonchyCalls.Add(stranger);

        // ---- someone decided by hand that this call belongs to a deal, and the link survived the next sync
        var manual = new TelefonchyCall
        {
            Cuid = "cuid-demo-0004", RowId = "48102", ServiceId = Service, DirectionRaw = "incoming",
            StatusRaw = "ANSWERED", SourceNumber = "07143200000", DestNumber = "02188770044", ExtenNumber = "102",
            ExtenName = "تیلور بروکس", WaitSeconds = 7, TalkSeconds = 315,
            RingAtUtc = now.AddDays(-2).Date.AddHours(9), StartedAtUtc = now.AddDays(-2).Date.AddHours(9).AddSeconds(7),
            EndedAtUtc = now.AddDays(-2).Date.AddHours(9).AddSeconds(322),
            Origin = TelefonchyCallOrigin.Api, ReceivedAtUtc = now.AddDays(-2).Date.AddHours(10),
            UpdatedAtUtc = now.AddDays(-2).Date.AddHours(11),
            MatchState = TelefonchyMatchState.Manual, MatchedAtUtc = now.AddDays(-2).Date.AddHours(11),
            OwnerId = taylor.Id, AccountId = accounts[4].Id, ContactId = contacts[9].Id, OpportunityId = opps[10].Id,
            RecordingState = TelefonchyRecordingState.Failed
        };
        manual.RawJson = ProviderPayload(manual.Cuid, "incoming", "ANSWERED", "07143200000", "02188770044",
            "102", 7, 315);
        db.TelefonchyCalls.Add(manual);
        LogCall(manual, "شماره در سیستم ثبت نبود؛ تیلور دستی آن را به مریدین سلامت وصل کرد.");

        // ---- a call that was refused, and one the provider never sent a CDR for
        db.TelefonchyCalls.Add(new TelefonchyCall
        {
            Cuid = "cuid-demo-0005", RowId = "48298", ServiceId = Service, DirectionRaw = "outgoing",
            StatusRaw = "BUSY", SourceNumber = "02191002233", DestNumber = leads[0].Phone,
            TrunkId = "trunk-2", ExtenNumber = "101", ExtenName = "جیمی ریورا", WaitSeconds = 0, TalkSeconds = 0,
            RingAtUtc = now.AddHours(-22), EndedAtUtc = now.AddHours(-22).AddSeconds(18),
            Origin = TelefonchyCallOrigin.Api, ReceivedAtUtc = now.AddHours(-21), UpdatedAtUtc = now.AddHours(-21),
            MatchState = TelefonchyMatchState.MatchedByPhone, MatchedAtUtc = now.AddHours(-21),
            OwnerId = jamie.Id, LeadId = leads[0].Id, RecordingState = TelefonchyRecordingState.None,
            // Deliberately never turned into a CRM call: an unanswerd ring is phone history, not work history.
            AnalysisState = TelefonchyAnalysisState.None
        });

        db.TelefonchyCalls.Add(new TelefonchyCall
        {
            Cuid = "cuid-demo-0006", ServiceId = Service, DirectionRaw = "incoming", StatusRaw = "ringing",
            SourceNumber = contacts[13].Mobile, SourceContactName = contacts[13].FullName,
            DestNumber = "02191002233", ExtenNumber = "100", WaitSeconds = 0,
            RingAtUtc = now.AddMinutes(-23), Origin = TelefonchyCallOrigin.Event, ReceivedAtUtc = now.AddMinutes(-23),
            UpdatedAtUtc = now.AddMinutes(-23), MatchState = TelefonchyMatchState.MatchedByText,
            MatchedAtUtc = now.AddMinutes(-23), OwnerId = users[1].Id, AccountId = accounts[7].Id,
            ContactId = contacts[13].Id, RecordingState = TelefonchyRecordingState.None,
            AnalysisState = TelefonchyAnalysisState.None
        });

        // ---- the raw webhook traffic.
        //
        // No row here carries TelefonchyEventState.Duplicate, even though the screen offers it as a filter: a
        // repeat delivery never becomes a second row. The ingestor looks the dedupe key up first and answers
        // with the row it already has, the duplicate being a flag on that response rather than a stored state,
        // and the unique index behind it is what makes a second insert impossible. A demo that showed one would
        // be showing a record the /telefonchy screen can never receive.
        db.TelefonchyEvents.AddRange(
            new TelefonchyEvent
            {
                Id = Guid.NewGuid(), Kind = TelefonchyEventKind.CallEvent, DedupeKey = "demo:ringing:cuid-demo-0001",
                EventName = "ringing", Cuid = "cuid-demo-0001", SourceNumber = negar.Mobile,
                DestNumber = "02191002233", PayloadJson = ProviderEvent("ringing", "cuid-demo-0001",
                    negar.Mobile),
                ReceivedAtUtc = answeredAt.AddSeconds(-19), State = TelefonchyEventState.Processed,
                RemoteIp = "5.160.8.24", CallRowId = mainCall.Id, ContactId = negar.Id, AccountId = accounts[0].Id
            },
            new TelefonchyEvent
            {
                Id = Guid.NewGuid(), Kind = TelefonchyEventKind.CallEvent, DedupeKey = "demo:hangup:cuid-demo-0001",
                EventName = "hangup", Cuid = "cuid-demo-0001", SourceNumber = negar.Mobile,
                DestNumber = "02191002233", PayloadJson = ProviderEvent("hangup", "cuid-demo-0001", negar.Mobile),
                ReceivedAtUtc = answeredAt.AddSeconds(430), State = TelefonchyEventState.Processed,
                RemoteIp = "5.160.8.24", CallRowId = mainCall.Id, ContactId = negar.Id, AccountId = accounts[0].Id
            },
            new TelefonchyEvent
            {
                Id = Guid.NewGuid(), Kind = TelefonchyEventKind.Cdr, DedupeKey = "demo:cdr:cuid-demo-0001",
                Cuid = "cuid-demo-0001", SourceNumber = negar.Mobile, DestNumber = "02191002233",
                PayloadJson = mainCall.RawJson ?? "{}", ReceivedAtUtc = answeredAt.AddSeconds(431),
                State = TelefonchyEventState.Processed, RemoteIp = "5.160.8.24", CallRowId = mainCall.Id,
                ContactId = negar.Id, AccountId = accounts[0].Id
            },
            new TelefonchyEvent
            {
                Id = Guid.NewGuid(), Kind = TelefonchyEventKind.IvrInput,
                DedupeKey = "demo:ivr:cuid-demo-0003", Cuid = "cuid-demo-0003", IvrDigits = "02144120002",
                SourceNumber = "09351122334", PayloadJson = "{\"cuid\":\"cuid-demo-0003\",\"digits\":\"02144120002\"}",
                ReceivedAtUtc = now.AddHours(-5).AddSeconds(40), State = TelefonchyEventState.Processed,
                RemoteIp = "5.160.8.24"
            },
            new TelefonchyEvent
            {
                Id = Guid.NewGuid(), Kind = TelefonchyEventKind.Unknown, DedupeKey = "demo:unknown:48301",
                PayloadJson = "{\"event_type\":\"support_ticket\",\"id\":\"48301\"}",
                ReceivedAtUtc = now.AddDays(-1).AddHours(-4), State = TelefonchyEventState.Ignored,
                RemoteIp = "5.160.8.24"
            },
            new TelefonchyEvent
            {
                Id = Guid.NewGuid(), Kind = TelefonchyEventKind.Cdr, DedupeKey = "demo:cdr:cuid-demo-broken",
                Cuid = "cuid-demo-broken", PayloadJson = "{\"cuid\":\"cuid-demo-broken\",\"started_at\":\"۱۴۰۴/۰۹/۲۱\"}",
                ReceivedAtUtc = now.AddHours(-9), State = TelefonchyEventState.Failed,
                Error = "تاریخ payload با هیچ قالب شناخته‌شدهٔ سرویس هم‌خوانی نداشت؛ صف تطبیق متوقف شد.",
                RemoteIp = "5.160.8.24"
            });

        // ---- click to call: one that connected, one the provider refused
        db.TelefonchySmartCalls.AddRange(
            new TelefonchySmartCall
            {
                Id = Guid.NewGuid(), RequestId = "req-demo-9001", OriginatedCallId = "orig-9001",
                Cuid = "cuid-demo-0002", ServiceId = Service, Exten = "101", Destination = contacts[6].Mobile!,
                CallStatus = "answered", CreatedById = jamie.Id, AccountId = accounts[2].Id,
                ContactId = contacts[6].Id, CreatedAtUtc = now.AddDays(-1).Date.AddHours(8).AddSeconds(-4),
                UpdatedAtUtc = now.AddDays(-1).Date.AddHours(8).AddSeconds(3)
            },
            new TelefonchySmartCall
            {
                Id = Guid.NewGuid(), RequestId = "req-demo-9002", ServiceId = Service, Exten = "103",
                Destination = leads[2].Phone ?? "05137700000", CallStatus = "failed",
                FailureReason = "داخلی ۱۰۳ در دسترس نبود؛ سرویس تماس را به صف بازگشت نفرستاد.",
                CreatedById = sam.Id, LeadId = leads[2].Id, CreatedAtUtc = now.AddHours(-7),
                UpdatedAtUtc = now.AddHours(-7).AddSeconds(9)
            });

        return;

        // Mirrors TelefonchyWriter.LogToCrmAsync: the CRM call, the timeline entry that points back at it, and
        // the link on the provider row. Anything the integration would refuse to write, the demo refuses too.
        Call LogCall(TelefonchyCall row, string? extraNote)
        {
            var inbound = string.Equals(row.DirectionRaw, "incoming", StringComparison.OrdinalIgnoreCase);
            var label = (inbound ? row.SourceContactName : row.DestContactName) ??
                        (inbound ? row.SourceNumber : row.DestNumber) ?? "شماره ناشناس";
            var talk = row.TalkSeconds ?? 0;
            var answered = talk > 0 || row.IsAnswered;
            var at = row.StartedAtUtc ?? row.RingAtUtc ?? row.ReceivedAtUtc;

            var notes = new List<string>();
            if (extraNote is not null) notes.Add(extraNote);
            notes.Add($"ثبت خودکار از تلفنچی — Cuid: {row.Cuid}");
            if (talk > 0) notes.Add($"گفتگو {talk} ثانیه");
            if (row.WaitSeconds is > 0) notes.Add($"انتظار {row.WaitSeconds} ثانیه");
            if (row.StatusRaw is { } status) notes.Add($"وضعیت: {status}");

            var call = new Call
            {
                Id = Guid.NewGuid(),
                Purpose = inbound ? $"تماس ورودی از {label}" : $"تماس با {label}",
                ScheduledAtUtc = at,
                Direction = inbound ? CallDirection.Inbound : CallDirection.Outbound,
                Status = answered ? CallStatus.Completed : CallStatus.Missed,
                Outcome = answered ? CallOutcome.Connected : CallOutcome.NoAnswer,
                DurationMinutes = talk <= 0 ? 0 : (int)Math.Ceiling(talk / 60d),
                Notes = string.Join(" | ", notes),
                CompletedAtUtc = answered ? row.EndedAtUtc ?? at : null,
                ReminderSent = true,
                ReminderMinutesBefore = 0,
                LeadId = row.LeadId,
                AccountId = row.AccountId,
                ContactId = row.ContactId,
                OpportunityId = row.OpportunityId,
                OwnerId = row.OwnerId,
                CreatedAtUtc = at,
                CreatedById = row.OwnerId
            };

            db.Calls.Add(call);
            db.Activities.Add(Activity.Create(ActivityType.Call,
                inbound ? "تماس ورودی ثبت شد" : "تماس خروجی ثبت شد", at, row.OwnerId, call.Purpose,
                leadId: call.LeadId, accountId: call.AccountId, contactId: call.ContactId,
                opportunityId: call.OpportunityId, callId: call.Id,
                metadata: new
                {
                    source = "telefonchy", cuid = row.Cuid, waitSeconds = row.WaitSeconds,
                    talkSeconds = row.TalkSeconds, status = row.StatusRaw
                }));

            row.CallId = call.Id;
            return call;
        }
    }

    /// <summary>A CDR body in the shape the provider posts, so the raw-payload panel on the screen shows real JSON.</summary>
    private static string ProviderPayload(string cuid, string direction, string status, string? from, string? to,
        string? exten, int wait, int talk)
        => $"{{\"cuid\":\"{cuid}\",\"direction\":\"{direction}\",\"status\":\"{status}\"," +
           $"\"srcnum\":\"{from}\",\"destnum\":\"{to}\",\"exten\":\"{exten}\"," +
           $"\"waitsec\":{wait},\"talksec\":{talk},\"date\":\"۱۴۰۴/۰۹/۲۱ ۱۱:۳۲\"}}";

    private static string ProviderEvent(string name, string cuid, string? from)
        => $"{{\"event\":\"{name}\",\"cuid\":\"{cuid}\",\"srcnum\":\"{from}\"}}";

    /// <summary>
    /// Thread three: the outside world reading from Orbit. A marketing hub that wants every fresh lead, a
    /// production ERP that only cares when money moves, and one URL that was switched off but kept its history.
    /// Every body here is the exact envelope <see cref="WebhookOutbox"/> serialises — same fields, same camelCase,
    /// same dedup digest — and every failed row carries the retry clock <see cref="WebhookDispatch"/> would have
    /// written, so the JSON a presenter expands on screen is the JSON a receiver actually gets. The dead and
    /// still-queued rows are on purpose: an outbox that is only ever green explains nothing about an outbox.
    /// </summary>
    private static void IntegrationScenario(OrbitDbContext db, List<User> users, List<Account> accounts,
        List<Contact> contacts, List<Lead> leads, List<PipelineStage> stages, List<Opportunity> opps,
        List<Call> calls, List<TaskItem> tasks, DateTime now)
    {
        var admin = users[0];
        var jamie = users[3];
        var taylor = users[4];
        var sam = users[5];

        // Derived from the endpoint name rather than random: restarting the demo stack must not rotate a secret a
        // presenter may have pasted into another screen, and the signature shown in the docs stays true.
        static string DemoSecret(string seed) =>
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"orbit-demo:{seed}"))).ToLowerInvariant();

        var marketing = new WebhookEndpoint
        {
            Id = Guid.NewGuid(),
            Url = "https://hooks.marketly.example/orbit",
            Secret = DemoSecret("marketly"),
            Description = "همگام‌سازی سرنخ‌های تازه و مشتری‌های قطعی با سامانه بازاریابی",
            EventsCsv = WebhookEvents.Join([
                WebhookEvents.LeadCreated, WebhookEvents.LeadQualified, WebhookEvents.ContactCreated,
                WebhookEvents.CustomerCreated, WebhookEvents.CallCompleted]),
            IsActive = true,
            CreatedAtUtc = now.AddDays(-46), CreatedById = admin.Id,
            UpdatedAtUtc = now.AddDays(-46), UpdatedById = admin.Id
        };

        var erp = new WebhookEndpoint
        {
            Id = Guid.NewGuid(),
            Url = "https://erp.nordsetlab.example/api/orbit/inbox",
            Secret = DemoSecret("erp"),
            Description = "صدور پیش‌فاکتور در سامانه تولید وقتی قرارداد جابه‌جا یا بسته می‌شود",
            EventsCsv = WebhookEvents.Join([
                WebhookEvents.DealStageMoved, WebhookEvents.DealWon,
                WebhookEvents.DealLost, WebhookEvents.TaskCompleted]),
            IsActive = true,
            CreatedAtUtc = now.AddDays(-31), CreatedById = admin.Id,
            UpdatedAtUtc = now.AddDays(-19), UpdatedById = admin.Id
        };

        var legacy = new WebhookEndpoint
        {
            Id = Guid.NewGuid(),
            Url = "https://legacy.azmoon-trade.example.net/orbit-callback",
            Secret = DemoSecret("azmoon"),
            Description = "سامانه‌ای که جایگزین شد؛ غیرفعال، فقط تاریخچه‌اش نگه داشته شده",
            EventsCsv = WebhookEvents.Join([WebhookEvents.DealWon]),
            IsActive = false,
            CreatedAtUtc = now.AddDays(-120), CreatedById = admin.Id,
            UpdatedAtUtc = now.AddDays(-25), UpdatedById = admin.Id
        };

        db.WebhookEndpoints.AddRange(marketing, erp, legacy);

        db.AuditLogs.AddRange(
            // The interceptor diffs every EntityBase, so opening an outbound pipe left a mark. Secret is on its
            // ignore list, which is exactly what the row below shows.
            AuditRow(admin, "create", marketing, new()
            {
                ["Url"] = marketing.Url,
                ["Description"] = marketing.Description,
                ["IsActive"] = true,
                ["EventsCsv"] = marketing.EventsCsv
            }, now.AddDays(-46), "10.0.4.9"),
            AuditRow(admin, "create", erp, new()
            {
                ["Url"] = erp.Url,
                ["Description"] = erp.Description,
                ["IsActive"] = true,
                ["EventsCsv"] = erp.EventsCsv
            }, now.AddDays(-31), "10.0.4.9"),
            // Switching an outbound pipe off is a change worth a trail — this is the row that answers
            // «چرا این آدرس غیرفعال است» without anybody having to remember.
            AuditRow(admin, "update", legacy, new()
            {
                ["IsActive"] = FromTo(true, false),
                ["Description"] = FromTo("سامانه قبلی ثبت سفارش", legacy.Description)
            }, now.AddDays(-25), "10.0.4.9"));

        var connected = calls.First(c => c.Status == CallStatus.Completed && c.CompletedAtUtc is not null);
        var finished = tasks.First(t => t.Status == TaskItemStatus.Completed && t.CompletedAtUtc is not null);

        // Sent, then the whole failure ladder. Each row is what one save would have queued for one endpoint.
        Send(marketing, WebhookEvents.LeadCreated, leads[9], LeadData(leads[9]), leads[9].CreatedAtUtc, jamie,
            WebhookDeliveryStatus.Sent, 201);
        Send(marketing, WebhookEvents.CustomerCreated, accounts[0], AccountData(accounts[0]),
            now.AddDays(-40), jamie, WebhookDeliveryStatus.Sent, 201);
        Send(marketing, WebhookEvents.ContactCreated, contacts[0], ContactData(contacts[0]),
            contacts[0].CreatedAtUtc, jamie, WebhookDeliveryStatus.Sent, 201);
        Send(erp, WebhookEvents.DealWon, opps[15], DealData(opps[15], stages[5].Id), opps[15].ClosedAtUtc!.Value,
            jamie, WebhookDeliveryStatus.Sent, 200);
        Send(marketing, WebhookEvents.CallCompleted, connected, CallData(connected), connected.CompletedAtUtc!.Value,
            users.Single(u => u.Id == connected.OwnerId), WebhookDeliveryStatus.Sent, 200);
        Send(erp, WebhookEvents.DealLost, opps[19], DealData(opps[19], stages[5].Id), opps[19].ClosedAtUtc!.Value,
            sam, WebhookDeliveryStatus.Sent, 204);
        Send(erp, WebhookEvents.DealStageMoved, opps[12], DealData(opps[12], stages[4].Id), now.AddDays(-5), taylor,
            WebhookDeliveryStatus.Sent, 200);
        Send(marketing, WebhookEvents.LeadCreated, leads[1], LeadData(leads[1]), leads[1].CreatedAtUtc, taylor,
            WebhookDeliveryStatus.Sent, 200);
        Send(erp, WebhookEvents.DealWon, opps[16], DealData(opps[16], stages[5].Id), opps[16].ClosedAtUtc!.Value,
            taylor, WebhookDeliveryStatus.Sent, 200, attempts: 2);

        // A receiver that kept answering 500 through the whole ladder. Dead is a state the operator has to be
        // able to see, and «دوباره ارسال کن» has to have something to point at.
        Send(erp, WebhookEvents.TaskCompleted, finished, TaskData(finished), finished.CompletedAtUtc!.Value, jamie,
            WebhookDeliveryStatus.Dead, 500, attempts: WebhookDispatch.MaxAttempts,
            error: "سامانه ERP هر پنج بار پاسخ ۵۰۰ داد؛ رویداد مرده شد تا مقصد را بررسی کنید.");

        // Mid-retry: three POSTs refused with 503, the fourth waiting for its +30 minute slot.
        Send(marketing, WebhookEvents.LeadCreated, leads[8], LeadData(leads[8]), leads[8].CreatedAtUtc, taylor,
            WebhookDeliveryStatus.Failed, 503, attempts: 3,
            error: "مقصد ۵۰۳ برگرداند؛ تلاش بعدی پس از پنجره بازگشت انجام می‌شود.");

        // The head of the queue: queued three minutes ago, first POST due in under a minute.
        Send(erp, WebhookEvents.DealStageMoved, opps[13], DealData(opps[13], stages[4].Id), now.AddMinutes(-3),
            jamie, WebhookDeliveryStatus.Pending, null);

        // A dead row on the switched-off URL, with the configuration reason rather than a receiver's answer.
        Send(legacy, WebhookEvents.DealWon, opps[17], DealData(opps[17], stages[5].Id), now.AddDays(-26), sam,
            WebhookDeliveryStatus.Dead, null, attempts: 0, error: "این آدرس وب‌هوک غیرفعال است.");

        Ping(marketing, now.AddDays(-46), admin, WebhookDeliveryStatus.Sent, 200);
        Ping(legacy, now.AddDays(-120), admin, WebhookDeliveryStatus.Failed, null,
            "اتصال برقرار نشد — میزبان پاسخ نمی‌دهد.");

        // ---------------------------------------------------------------- api keys
        //
        // Three keys, three truths: one published value a presenter can type into any client, one whose secret
        // left the building the moment it was created (exactly like a real key), and one revoked.
        const string DemoKey = "orbit_DEMOreadonly4f8b2c1a9e7d6053b2c1d4e7f0a3b6c9";

        var demoRow = new ApiKey
        {
            Id = Guid.NewGuid(), UserId = admin.Id, Name = "کلید نمایشی — فقط خواندنی",
            TokenHash = ApiKeyAuthenticator.Hash(DemoKey), Prefix = DemoKey[..12],
            LastUsedAtUtc = now.AddHours(-20), CreatedByIp = "127.0.0.1",
            CreatedAtUtc = now.AddDays(-14), CreatedById = admin.Id
        };

        var erpKey = new ApiKey
        {
            Id = Guid.NewGuid(), UserId = jamie.Id, Name = "همگام‌ساز ERP",
            // Handed out once at creation and never stored, so the demo keeps only the fingerprint — the same
            // thing a production key keeps. The raw value is unrecoverable here on purpose.
            TokenHash = ApiKeyAuthenticator.Hash("orbit_c2f6aa9e13b74d508e4c06ad9b73f21e5c8a04d7"),
            Prefix = "orbit_c2f6aa", ExpiresAtUtc = now.AddDays(196), LastUsedAtUtc = now.AddMinutes(-14),
            CreatedByIp = "10.0.4.21", CreatedAtUtc = now.AddDays(-31), CreatedById = admin.Id
        };

        var retiredKey = new ApiKey
        {
            Id = Guid.NewGuid(), UserId = taylor.Id, Name = "اسکریپت داخلی (لغو شده)",
            TokenHash = ApiKeyAuthenticator.Hash("orbit_7d1c93be58af20e6c4d91b7fa30e5842cc61d9f0"),
            Prefix = "orbit_7d1c93", ExpiresAtUtc = now.AddDays(40), RevokedAtUtc = now.AddDays(-9),
            LastUsedAtUtc = now.AddDays(-12), CreatedByIp = "10.0.4.21",
            CreatedAtUtc = now.AddDays(-80), CreatedById = taylor.Id
        };

        db.ApiKeys.AddRange(demoRow, erpKey, retiredKey);

        db.AuditLogs.AddRange(
            AuditRow(admin, "create", demoRow, new()
            {
                ["Name"] = demoRow.Name,
                ["Prefix"] = demoRow.Prefix,
                ["LastUsedAtUtc"] = demoRow.LastUsedAtUtc,
                ["CreatedByIp"] = demoRow.CreatedByIp
            }, now.AddDays(-14), "127.0.0.1"),
            AuditRow(admin, "update", retiredKey, new()
            {
                ["RevokedAtUtc"] = FromTo(null, retiredKey.RevokedAtUtc)
            }, now.AddDays(-9), "10.0.4.9"));

        return;

        // The envelope of WebhookOutbox, byte for byte: delivery id first, then the event, the record it speaks
        // of, who moved it, and the allow-listed fields — serialised with the same options so the dedup digest
        // matches the one the real outbox would have produced for this row.
        void Deliver(WebhookEndpoint endpoint, string eventName, EntityBase entity, object data, DateTime at,
            WebhookDeliveryStatus status, int? responseCode, int attempts, string? error, User actor)
        {
            var id = Guid.NewGuid();
            var dataJson = JsonSerializer.Serialize(data, WebhookOutbox.Json);
            using var document = JsonDocument.Parse(dataJson);
            var payload = JsonSerializer.Serialize(new
            {
                id,
                @event = eventName,
                entityType = entity.GetType().Name,
                entityId = entity.Id,
                occurredAtUtc = at,
                actor = new { id = actor.Id, name = actor.DisplayName },
                data = document.RootElement.Clone()
            }, WebhookOutbox.Json);

            db.WebhookDeliveries.Add(new WebhookDelivery
            {
                Id = id,
                EndpointId = endpoint.Id,
                Event = eventName,
                Payload = payload,
                DedupKey = WebhookOutbox.DedupKey(eventName, entity, dataJson),
                Status = status,
                Attempts = attempts,
                // The same clock AttemptAsync writes: a failed row waits one rung of the ladder, a terminal one
                // stops where it fell.
                NextAttemptAtUtc = status switch
                {
                    WebhookDeliveryStatus.Pending => at.AddMinutes(1),
                    WebhookDeliveryStatus.Failed => at + WebhookDispatch.Backoff[
                        Math.Min(Math.Max(attempts - 1, 0), WebhookDispatch.Backoff.Count - 1)],
                    _ => at
                },
                CreatedAtUtc = at,
                SentAtUtc = status == WebhookDeliveryStatus.Sent ? at.AddSeconds(1) : null,
                ResponseCode = responseCode,
                LastError = error
            });
        }

        void Send(WebhookEndpoint endpoint, string eventName, EntityBase entity, object data, DateTime at,
            User actor, WebhookDeliveryStatus status, int? responseCode, int attempts = 1, string? error = null)
            => Deliver(endpoint, eventName, entity, data, at, status, responseCode, attempts, error, actor);

        void Ping(WebhookEndpoint endpoint, DateTime at, User actor, WebhookDeliveryStatus status,
            int? responseCode, string? error = null)
        {
            var id = Guid.NewGuid();
            var payload = JsonSerializer.Serialize(new
            {
                id,
                @event = WebhookEvents.Ping,
                occurredAtUtc = at,
                data = new
                {
                    endpointId = endpoint.Id,
                    message = "آزمون اتصال از Orbit. این بدنه با کلید همین آدرس امضا شده است.",
                    events = endpoint.Events
                }
            }, WebhookOutbox.Json);

            db.WebhookDeliveries.Add(new WebhookDelivery
            {
                Id = id,
                EndpointId = endpoint.Id,
                Event = WebhookEvents.Ping,
                Payload = payload,
                DedupKey = $"{WebhookEvents.Ping}:{endpoint.Id}:{id:N}",
                Status = status,
                Attempts = status == WebhookDeliveryStatus.Sent ? 1 : 0,
                NextAttemptAtUtc = at,
                CreatedAtUtc = at,
                SentAtUtc = status == WebhookDeliveryStatus.Sent ? at.AddSeconds(1) : null,
                ResponseCode = responseCode,
                LastError = error
            });
        }

        // The allow-list of WebhookEvents.EventsFor, copied field for field. If a payload here and a payload the
        // outbox produces ever disagree, the demo is showing a contract that does not exist.

        static object LeadData(Lead x) => new
        {
            id = x.Id,
            fullName = x.FullName,
            type = x.Type.ToString(),
            companyName = x.CompanyName,
            jobTitle = x.JobTitle,
            email = x.Email,
            phone = x.Phone,
            city = x.City,
            channel = x.Channel,
            status = x.Status.ToString(),
            qualification = x.Qualification.ToString(),
            priority = x.Priority.ToString(),
            estimatedValue = x.EstimatedValue,
            currencyCode = x.CurrencyCode,
            ownerId = x.OwnerId,
            followUpAtUtc = x.FollowUpAtUtc,
            createdAtUtc = x.CreatedAtUtc
        };

        static object ContactData(Contact x) => new
        {
            id = x.Id,
            firstName = x.FirstName,
            lastName = x.LastName,
            email = x.Email,
            phone = x.Phone,
            mobile = x.Mobile,
            city = x.City,
            ownerId = x.OwnerId,
            createdAtUtc = x.CreatedAtUtc
        };

        static object AccountData(Account x) => new
        {
            id = x.Id,
            name = x.Name,
            type = x.Type.ToString(),
            status = x.Status.ToString(),
            industry = x.Industry,
            city = x.City,
            phone = x.Phone,
            email = x.Email,
            website = x.Website,
            ownerId = x.OwnerId,
            customerSinceUtc = x.CustomerSinceUtc,
            createdAtUtc = x.CreatedAtUtc
        };

        static object DealData(Opportunity x, Guid? previousStageId) => new
        {
            id = x.Id,
            title = x.Title,
            accountId = x.AccountId,
            leadId = x.LeadId,
            stageId = x.StageId,
            previousStageId,
            status = x.Status.ToString(),
            ownerId = x.OwnerId,
            amount = x.Amount,
            currencyCode = x.CurrencyCode,
            probability = x.Probability,
            priority = x.Priority.ToString(),
            expectedCloseDateUtc = x.ExpectedCloseDateUtc,
            lostReason = x.LostReason,
            closedAtUtc = x.ClosedAtUtc,
            createdAtUtc = x.CreatedAtUtc
        };

        static object CallData(Call x) => new
        {
            id = x.Id,
            purpose = x.Purpose,
            direction = x.Direction.ToString(),
            status = x.Status.ToString(),
            outcome = x.Outcome?.ToString(),
            durationMinutes = x.DurationMinutes,
            scheduledAtUtc = x.ScheduledAtUtc,
            completedAtUtc = x.CompletedAtUtc,
            followUpAtUtc = x.FollowUpAtUtc,
            leadId = x.LeadId,
            accountId = x.AccountId,
            contactId = x.ContactId,
            opportunityId = x.OpportunityId,
            ownerId = x.OwnerId,
            createdAtUtc = x.CreatedAtUtc
        };

        static object TaskData(TaskItem x) => new
        {
            id = x.Id,
            title = x.Title,
            priority = x.Priority.ToString(),
            status = x.Status.ToString(),
            dueAtUtc = x.DueAtUtc,
            completedAtUtc = x.CompletedAtUtc,
            leadId = x.LeadId,
            accountId = x.AccountId,
            contactId = x.ContactId,
            opportunityId = x.OpportunityId,
            callId = x.CallId,
            ownerId = x.OwnerId,
            createdAtUtc = x.CreatedAtUtc
        };
    }

    /// <summary>
    /// Thread four: the rules that decide which half of the week above a given login can see, and the numbers
    /// behind every total. Five permission overrides, chosen so that logging in as <c>taylor.brooks</c> and then
    /// as <c>sam.wilson</c> visibly changes the interface — one loses the send button, the other gains a menu.
    /// Then the audit trail of the business changes those two people made during the week, and last the rate
    /// history behind every total: it ends on a manual row equal to the live rate, so the money table can
    /// explain where its own number came from.
    /// </summary>
    private static void AccessScenario(OrbitDbContext db, List<User> users, List<Account> accounts,
        List<Lead> leads, List<Opportunity> opps, List<Currency> currencies, DateTime now)
    {
        var alex = users[1];
        var jordan = users[2];
        var jamie = users[3];
        var taylor = users[4];
        var sam = users[5];

        // Role defaults are one thing; what a manager decided about a person is another. Both directions are
        // seeded, because «why can't this rep delete a deal» and «why can this rep see the audit log» are the
        // same feature seen from two seats.
        var samAudit = Grant(sam, Permissions.AuditView, true);
        var samExport = Grant(sam, Permissions.ReportsExport, true);
        var jamiePipeline = Grant(jamie, Permissions.PipelineManage, true);
        var taylorSend = Grant(taylor, Permissions.MessagesSend, false);
        var jordanTeam = Grant(jordan, Permissions.TeamManage, false);
        db.UserPermissions.AddRange(samAudit, samExport, jamiePipeline, taylorSend, jordanTeam);

        static UserPermission Grant(User user, string code, bool granted) =>
            new() { Id = Guid.NewGuid(), UserId = user.Id, Code = code, Granted = granted };

        var fleet = opps[8];      // پشتیبانی ناوگان — آسمان پارس
        var clinic = opps[19];    // تأمین تجهیزات مطب — مریدین سلامت

        db.AuditLogs.AddRange(
            // Deliberately nothing about the five rows above: UserPermission is not an EntityBase, so the
            // interceptor never sees it and a real deployment leaves no trail for a permission change. Inventing
            // one here would put an event on the audit screen that no amount of clicking can reproduce.
            //
            // What is left is the three rows a curious visitor actually clicks: a move on the board, a customer
            // switched on, a deal written off. Bookkeeping columns are absent because the interceptor never
            // diffs them, and so are foreign keys.
            AuditRow(jamie, "update", fleet, new()
            {
                ["Amount"] = FromTo(2_100_000_000m, fleet.Amount),
                ["Probability"] = FromTo(40, fleet.Probability),
                ["NextAction"] = FromTo("پیگیری تأیید لیست قطعات", "هماهنگی بازدید فنی")
            }, now.AddDays(-6), "10.0.4.23"),
            AuditRow(alex, "update", accounts[0], new()
            {
                ["Status"] = FromTo(AccountStatus.Prospect, accounts[0].Status),
                ["CustomerSinceUtc"] = FromTo(null, accounts[0].CustomerSinceUtc)
            }, accounts[0].CustomerSinceUtc!.Value, "10.0.4.11"),
            AuditRow(taylor, "update", leads[8], new()
            {
                ["Qualification"] = FromTo(LeadQualification.Unknown, leads[8].Qualification),
                ["FollowUpAtUtc"] = FromTo(null, leads[8].FollowUpAtUtc)
            }, now.AddDays(-4), "10.0.4.31"),
            AuditRow(sam, "update", clinic, new()
            {
                ["Status"] = FromTo(OpportunityStatus.Open, OpportunityStatus.Lost),
                ["Probability"] = FromTo(70, 0),
                ["LostReason"] = FromTo(null, clinic.LostReason),
                ["ClosedAtUtc"] = FromTo(null, clinic.ClosedAtUtc)
            }, clinic.ClosedAtUtc!.Value, "10.0.4.44"));

        // ---------------------------------------------------------------- currency rates
        //
        // The history the settings screen shows next to «آخرین به‌روزرسانی»: the feed moving for weeks, then an
        // operator correcting the rial by hand. The last row of every series equals Currency.ToDefaultRate, so
        // the table and the live rate never disagree.
        var history = new Dictionary<string, (int DaysBack, decimal Rate)[]>
        {
            ["USD"] = [(28, 1_085_000m), (21, 1_102_000m), (14, 1_126_000m), (7, 1_141_000m), (2, 1_150_000m)],
            ["EUR"] = [(21, 1_198_000m), (7, 1_226_000m), (2, 1_240_000m)],
            ["AED"] = [(21, 302_000m), (7, 309_000m), (2, 313_000m)],
            ["GBP"] = [(21, 1_402_000m), (7, 1_438_000m), (2, 1_460_000m)],
            ["CNY"] = [(21, 152_000m), (7, 157_500m), (2, 160_000m)]
        };

        foreach (var currency in currencies.Where(c => history.ContainsKey(c.Code)))
        {
            var points = history[currency.Code];
            decimal? previous = null;

            for (var i = 0; i < points.Length; i++)
            {
                // The newest point is the operator's correction, not a fetch: FxRateSync writes «دستی» for a
                // typed-in rate so history never reads like a machine did it.
                var last = i == points.Length - 1;
                var readAt = now.AddDays(-points[i].DaysBack).Date.AddHours(6).AddMinutes(40 + i * 7);

                db.CurrencyRates.Add(new CurrencyRate
                {
                    Id = Guid.NewGuid(),
                    CurrencyCode = currency.Code,
                    ToDefaultRate = points[i].Rate,
                    PreviousRate = previous is { } before && before != points[i].Rate ? before : null,
                    Source = last ? FxRateProviders.Manual : "open.er-api.com (USD)",
                    SourceNote = last
                        ? "ثبت دستی توسط مدیر سیستم — هم‌تراز با فاکتورهای صادرشده این ماه"
                        : RateNote(readAt),
                    FetchedAtUtc = readAt
                });

                previous = points[i].Rate;
            }
        }
    }

    /// <summary>
    /// <see cref="FxRateSync"/>'s own note format, invariant on purpose: the string is stored next to the word
    /// UTC, and under a Persian server profile a locale-aware date would write a Solar year there.
    /// </summary>
    private static string RateNote(DateTime readAt)
    {
        var culture = System.Globalization.CultureInfo.InvariantCulture;
        var quoted = readAt.AddMinutes(-14);
        return $"زمان نرخِ منبع {quoted.ToString("yyyy-MM-dd HH:mm", culture)} UTC · " +
               $"خوانده‌شده {readAt.ToString("yyyy-MM-dd HH:mm", culture)} UTC";
    }

    /// <summary>One side of a diff exactly as <c>AuditSaveChangesInterceptor</c> writes it.</summary>
    private static object FromTo(object? from, object? to) => new { from, to };

    /// <summary>
    /// A trail row in the interceptor's own shape: the actor's user name rather than display name, the CLR type
    /// name as the entity type, and a JSON dictionary built the same way — which is why the enum values below
    /// arrive as numbers, because that is what a default serialiser does with a boxed enum and the demo is not
    /// going to disagree with production about how a diff looks.
    /// </summary>
    private static AuditLog AuditRow(User actor, string action, EntityBase entity,
        Dictionary<string, object?> changes, DateTime at, string? ip) => new()
    {
        Id = Guid.NewGuid(),
        UserId = actor.Id,
        UserName = actor.UserName,
        Action = action,
        EntityType = entity.GetType().Name,
        EntityId = entity.Id,
        ChangesJson = JsonSerializer.Serialize(changes),
        IpAddress = ip,
        CreatedAtUtc = at
    };
}
