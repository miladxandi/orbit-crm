using Orbit.Application;
using Orbit.Application.Common;
using Orbit.Domain;

namespace Orbit.Ui.Services;

/// <summary>
/// The single Persian vocabulary of the CRM. Screens never hardcode a status word, so a label
/// change here reaches every table, badge, filter and form.
/// </summary>
public static class OrbitLabels
{
    public static string LeadStatusLabel(LeadStatus value) => value switch
    {
        LeadStatus.New => "جدید",
        LeadStatus.Contacted => "تماس گرفته شد",
        LeadStatus.Qualified => "واجد شرایط",
        LeadStatus.Unqualified => "غيرمناسب",
        LeadStatus.Converted => "تبدیل شده",
        _ => value.ToString()
    };

    public static string LeadQualificationLabel(LeadQualification value) => value switch
    {
        LeadQualification.Unknown => "نامشخص",
        LeadQualification.Cold => "سرد",
        LeadQualification.Warm => "میل‌مند",
        LeadQualification.Hot => "جدی",
        _ => value.ToString()
    };

    public static string AccountTypeLabel(AccountType value) => value switch
    {
        AccountType.Corporate => "حقوقی",
        AccountType.Individual => "حقیقی",
        _ => value.ToString()
    };

    public static string AccountStatusLabel(AccountStatus value) => value switch
    {
        AccountStatus.Prospect => "در جریان",
        AccountStatus.Active => "فعال",
        AccountStatus.Inactive => "غیرفعال",
        AccountStatus.Churned => "از دست رفته",
        _ => value.ToString()
    };

    public static string PriorityLabel(Priority value) => value switch
    {
        Priority.Low => "کم",
        Priority.Medium => "متوسط",
        Priority.High => "زیاد",
        _ => value.ToString()
    };

    public static string RelationshipTypeLabel(RelationshipType value) => value switch
    {
        RelationshipType.PrimaryContact => "مخاطب اصلی",
        RelationshipType.DecisionMaker => "تصمیم‌گیرنده",
        RelationshipType.TechnicalEvaluator => "کارشناس فنی",
        RelationshipType.Procurement => "تدارکات",
        RelationshipType.Influencer => "تأثیرگذار",
        RelationshipType.Champion => "حمایت‌کننده",
        RelationshipType.User => "کاربر نهایی",
        RelationshipType.Other => "سایر",
        _ => value.ToString()
    };

    public static string RelationshipStatusLabel(RelationshipStatus value) => value switch
    {
        RelationshipStatus.Active => "فعال",
        RelationshipStatus.Inactive => "غیرفعال",
        RelationshipStatus.Ended => "پایان یافته",
        _ => value.ToString()
    };

    public static string OpportunityStatusLabel(OpportunityStatus value) => value switch
    {
        OpportunityStatus.Open => "باز",
        OpportunityStatus.Won => "برنده",
        OpportunityStatus.Lost => "باخته",
        _ => value.ToString()
    };

    public static string CallStatusLabel(CallStatus value) => value switch
    {
        CallStatus.Planned => "برنامه‌ریزی شده",
        CallStatus.Completed => "انجام شده",
        CallStatus.Cancelled => "لغو شده",
        CallStatus.Missed => "بی‌پاسخ",
        _ => value.ToString()
    };

    public static string CallDirectionLabel(CallDirection value) => value switch
    {
        CallDirection.Outbound => "خروجی",
        CallDirection.Inbound => "ورودی",
        _ => value.ToString()
    };

        public static string CallOutcomeLabel(CallOutcome value) => value switch
    {
        CallOutcome.Connected => "ارتباط برقرار شد",
        CallOutcome.NoAnswer => "پاسخ داده نشد",
        CallOutcome.Voicemail => "پیام صوتی",
        CallOutcome.Rescheduled => "جابه‌جا شد",
        CallOutcome.WrongPerson => "فرد اشتباه",
        CallOutcome.CallbackRequested => "درخواست تماس مجدد",
        _ => value.ToString()
    };

    public static string TaskStatusLabel(TaskItemStatus value) => value switch
    {
        TaskItemStatus.Open => "باز",
        TaskItemStatus.InProgress => "در حال انجام",
        TaskItemStatus.Completed => "انجام شده",
        TaskItemStatus.Cancelled => "لغو شده",
        _ => value.ToString()
    };

    public static string ActivityTypeLabel(ActivityType value) => value switch
    {
        ActivityType.Call => "تماس",
        ActivityType.Meeting => "جلسه",
        ActivityType.Note => "یادداشت",
        ActivityType.Email => "ایمیل",
        ActivityType.StatusChange => "تغییر وضعیت",
        ActivityType.DealUpdate => "به‌روزرسانی فرصت",
        ActivityType.Task => "کار",
        ActivityType.FollowUp => "پیگیری",
        ActivityType.Conversion => "تبدیل سرنخ",
        ActivityType.RelationshipChange => "ارتباط",
        ActivityType.File => "فایل",
        ActivityType.Created => "ایجاد",
        _ => value.ToString()
    };

    public static string UserRoleLabel(UserRole value) => value switch
    {
        UserRole.SalesRepresentative => "کارشناس فروش",
        UserRole.SalesManager => "مدیر فروش",
        UserRole.Administrator => "مدیر سیستم",
        _ => value.ToString()
    };

    public static string DataScopeLabel(DataScope value) => value switch
    {
        DataScope.Own => "فقط رکوردهای خودم",
        DataScope.Team => "رکوردهای تیم من",
        DataScope.All => "همه رکوردها",
        _ => value.ToString()
    };

    public static string ExportFormatLabel(ExportFormat value) => value switch
    {
        ExportFormat.Csv => "CSV",
        ExportFormat.Excel => "Excel",
        _ => value.ToString()
    };

    /// <summary>Tone drives the badge colour, so a status reads the same on every screen.</summary>
    public static Tone LeadStatusTone(LeadStatus value) => value switch
    {
        LeadStatus.New => Tone.Info,
        LeadStatus.Contacted => Tone.Brand,
        LeadStatus.Qualified => Tone.Success,
        LeadStatus.Unqualified => Tone.Danger,
        LeadStatus.Converted => Tone.Success,
        _ => Tone.Neutral
    };

    public static Tone PriorityTone(Priority value) => value switch
    {
        Priority.High => Tone.Danger,
        Priority.Medium => Tone.Warning,
        _ => Tone.Neutral
    };

    public static Tone AccountStatusTone(AccountStatus value) => value switch
    {
        AccountStatus.Active => Tone.Success,
        AccountStatus.Prospect => Tone.Info,
        AccountStatus.Inactive => Tone.Neutral,
        AccountStatus.Churned => Tone.Danger,
        _ => Tone.Neutral
    };

    public static Tone CallStatusTone(CallStatus value) => value switch
    {
        CallStatus.Planned => Tone.Info,
        CallStatus.Completed => Tone.Success,
        CallStatus.Cancelled => Tone.Neutral,
        CallStatus.Missed => Tone.Danger,
        _ => Tone.Neutral
    };

    public static Tone CallOutcomeTone(CallOutcome value) => value switch
    {
        CallOutcome.Connected => Tone.Success,
        CallOutcome.NoAnswer => Tone.Danger,
        CallOutcome.Voicemail => Tone.Warning,
        CallOutcome.Rescheduled => Tone.Warning,
        CallOutcome.WrongPerson => Tone.Neutral,
        CallOutcome.CallbackRequested => Tone.Info,
        _ => Tone.Neutral
    };

    public static Tone TaskStatusTone(TaskItemStatus value) => value switch
    {
        TaskItemStatus.Open => Tone.Info,
        TaskItemStatus.InProgress => Tone.Brand,
        TaskItemStatus.Completed => Tone.Success,
        TaskItemStatus.Cancelled => Tone.Neutral,
        _ => Tone.Neutral
    };

    public static Tone OpportunityStatusTone(OpportunityStatus value) => value switch
    {
        OpportunityStatus.Open => Tone.Info,
        OpportunityStatus.Won => Tone.Success,
        OpportunityStatus.Lost => Tone.Danger,
        _ => Tone.Neutral
    };

    /// <summary>The provider writes direction in its own English wording; everything else shows Persian.</summary>
    public static string TelefonchyDirectionLabel(string? raw) => raw?.Trim().ToLowerInvariant() switch
    {
        "incoming" or "inbound" => "ورودی",
        "outgoing" or "outbound" => "خروجی",
        null or "" => "—",
        _ => raw!
    };

    public static Tone TelefonchyDirectionTone(string? raw)
        => raw?.Trim().ToLowerInvariant() is "incoming" or "inbound" ? Tone.Info : Tone.Neutral;

    public static string TelefonchyMatchLabel(TelefonchyMatchState value) => value switch
    {
        TelefonchyMatchState.Unmatched => "نامشخص",
        TelefonchyMatchState.MatchedByExtension => "فقط داخلی",
        TelefonchyMatchState.MatchedByPhone => "شماره",
        TelefonchyMatchState.MatchedByText => "نام",
        TelefonchyMatchState.Manual => "دستی",
        TelefonchyMatchState.Ignored => "بی‌اهمیت",
        _ => value.ToString()
    };

    public static Tone TelefonchyMatchTone(TelefonchyMatchState value) => value switch
    {
        TelefonchyMatchState.Manual => Tone.Success,
        TelefonchyMatchState.MatchedByPhone or TelefonchyMatchState.MatchedByText => Tone.Brand,
        TelefonchyMatchState.MatchedByExtension => Tone.Info,
        TelefonchyMatchState.Ignored => Tone.Neutral,
        _ => Tone.Warning
    };

    public static string TelefonchyAnalysisLabel(TelefonchyAnalysisState value) => value switch
    {
        TelefonchyAnalysisState.None => "درخواست نشده",
        TelefonchyAnalysisState.Requested => "در صف",
        TelefonchyAnalysisState.Running => "در حال تحلیل",
        TelefonchyAnalysisState.Completed => "آماده",
        TelefonchyAnalysisState.Failed => "ناموفق",
        _ => value.ToString()
    };

    public static Tone TelefonchyAnalysisTone(TelefonchyAnalysisState value) => value switch
    {
        TelefonchyAnalysisState.Completed => Tone.Success,
        TelefonchyAnalysisState.Failed => Tone.Danger,
        TelefonchyAnalysisState.None => Tone.Neutral,
        _ => Tone.Info
    };

    public static string TelefonchyRecordingLabel(TelefonchyRecordingState value) => value switch
    {
        TelefonchyRecordingState.None => "دریافت نشده",
        TelefonchyRecordingState.NotAvailable => "موجود نیست",
        TelefonchyRecordingState.Stored => "ذخیره شده",
        TelefonchyRecordingState.Failed => "خطا در دریافت",
        _ => value.ToString()
    };

    public static Tone TelefonchyRecordingTone(TelefonchyRecordingState value) => value switch
    {
        TelefonchyRecordingState.Stored => Tone.Success,
        TelefonchyRecordingState.Failed => Tone.Danger,
        TelefonchyRecordingState.NotAvailable => Tone.Neutral,
        _ => Tone.Info
    };

    public static string TelefonchyOriginLabel(TelefonchyCallOrigin value) => value switch
    {
        TelefonchyCallOrigin.Webhook => "وب‌هوک",
        TelefonchyCallOrigin.Api => "همگام‌سازی",
        TelefonchyCallOrigin.Event => "رویداد",
        _ => value.ToString()
    };

    public static string TelefonchyEventKindLabel(TelefonchyEventKind value) => value switch
    {
        TelefonchyEventKind.Unknown => "ناشناس",
        TelefonchyEventKind.CallEvent => "رویداد تماس",
        TelefonchyEventKind.Cdr => "گزارش تماس",
        TelefonchyEventKind.IvrInput => "تلفن‌گویا",
        _ => value.ToString()
    };

    public static string TelefonchyEventStateLabel(TelefonchyEventState value) => value switch
    {
        TelefonchyEventState.Received => "رسیده",
        TelefonchyEventState.Processed => "پردازش شد",
        TelefonchyEventState.Duplicate => "تکراری",
        TelefonchyEventState.Ignored => "نادیده",
        TelefonchyEventState.Failed => "ناموفق",
        _ => value.ToString()
    };

    public static Tone TelefonchyEventStateTone(TelefonchyEventState value) => value switch
    {
        TelefonchyEventState.Processed => Tone.Success,
        TelefonchyEventState.Failed => Tone.Danger,
        TelefonchyEventState.Duplicate => Tone.Info,
        _ => Tone.Neutral
    };

    public static string NavSection(string key) => key switch
    {
        "dashboard" => "داشبورد",
        "leads" => "سرنخ‌ها",
        "customers" => "مشتریان",
        "contacts" => "مخاطبان",
        "deals" => "فرصت‌های فروش",
        "pipeline" => "خطوط فروش",
        "calls" => "تماس‌ها و پیگیری‌ها",
        "telefonchy" => "تلفن ابری",
        "tasks" => "کارها",
        "activities" => "فعالیت‌ها",
        "reports" => "گزارش‌ها",
        "team" => "تیم فروش",
        "settings" => "تنظیمات",
        _ => key
    };

    /// <summary>
    /// One-line wording for narrow panels. The bottom tab strip splits 100% into four columns, so a label that
    /// wraps costs the icon its marker, and the phone drawer has the same room problem; only the desktop sidebar
    /// keeps the full name from <see cref="NavSection"/>.
    /// </summary>
    public static string NavSectionShort(string key) => key switch
    {
        "calls" => "پیگیری",
        _ => NavSection(key)
    };
}

public enum Tone
{
    Neutral,
    Brand,
    Success,
    Warning,
    Danger,
    Info
}
