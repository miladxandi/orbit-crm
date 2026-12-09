using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Orbit.Domain;
using Orbit.Domain.Crm;
using Orbit.Domain.Identity;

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
        db.Currencies.AddRange(Currencies());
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
}
