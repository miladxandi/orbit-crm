using Orbit.Application.Common;
using Orbit.Application.Dtos;
using Orbit.Domain;

namespace Orbit.Application;

public interface ILeadService
{
    Task<PagedResult<LeadListItemDto>> ListAsync(LeadFilters filters, CancellationToken ct = default);
    Task<LeadTabCounts> CountsAsync(LeadFilters filters, CancellationToken ct = default);
    Task<LeadDto> GetAsync(Guid id, CancellationToken ct = default);
    Task<LeadDto> CreateAsync(CreateLeadRequest request, CancellationToken ct = default);
    Task<LeadDto> UpdateAsync(Guid id, UpdateLeadRequest request, CancellationToken ct = default);
    Task DeleteAsync(Guid id, CancellationToken ct = default);
    Task<LeadDto> AssignAsync(Guid id, Guid ownerId, CancellationToken ct = default);
    Task<LeadDto> SetStatusAsync(Guid id, LeadStatus status, CancellationToken ct = default);
    Task<LeadDto> SetFollowUpAsync(Guid id, DateTime? followUpAtUtc, CancellationToken ct = default);
    Task<ConvertLeadResult> ConvertAsync(Guid id, ConvertLeadRequest request, CancellationToken ct = default);
}

public interface IAccountService
{
    Task<PagedResult<AccountListItemDto>> ListAsync(AccountFilters filters, CancellationToken ct = default);
    Task<AccountTabCounts> CountsAsync(AccountFilters filters, CancellationToken ct = default);
    Task<AccountDto> GetAsync(Guid id, CancellationToken ct = default);
    Task<AccountDto> CreateAsync(CreateAccountRequest request, CancellationToken ct = default);
    Task<AccountDto> UpdateAsync(Guid id, UpdateAccountRequest request, CancellationToken ct = default);
    Task DeleteAsync(Guid id, CancellationToken ct = default);
    Task<AccountDto> AssignAsync(Guid id, Guid ownerId, CancellationToken ct = default);

    /// <summary>Existing accounts that look like the input, used to stop duplicates.</summary>
    Task<IReadOnlyList<AccountListItemDto>> FindSimilarAsync(string? name, string? email, string? nationalId,
        CancellationToken ct = default);
}

public interface IContactService
{
    Task<PagedResult<ContactListItemDto>> ListAsync(ContactFilters filters, CancellationToken ct = default);
    Task<ContactTabCounts> CountsAsync(ContactFilters filters, CancellationToken ct = default);
    Task<ContactDto> GetAsync(Guid id, CancellationToken ct = default);
    Task<ContactDto> CreateAsync(CreateContactRequest request, CancellationToken ct = default);
    Task<ContactDto> UpdateAsync(Guid id, UpdateContactRequest request, CancellationToken ct = default);
    Task DeleteAsync(Guid id, CancellationToken ct = default);
    Task<IReadOnlyList<ContactListItemDto>> FindSimilarAsync(string? email, string? name, CancellationToken ct = default);
}

public interface IRelationshipService
{
    Task<RelationshipDto> CreateAsync(UpsertRelationshipRequest request, CancellationToken ct = default);
    Task<RelationshipDto> UpdateAsync(Guid id, UpsertRelationshipRequest request, CancellationToken ct = default);
    Task DeleteAsync(Guid id, CancellationToken ct = default);
    Task<IReadOnlyList<RelationshipDto>> ForAccountAsync(Guid accountId, CancellationToken ct = default);
    Task<IReadOnlyList<RelationshipDto>> ForContactAsync(Guid contactId, CancellationToken ct = default);

    /// <summary>The two hops around a company: its people, and the other companies each of them sits at.</summary>
    Task<RelationshipNetworkDto> AccountNetworkAsync(Guid accountId, CancellationToken ct = default);

    /// <summary>The two hops around a person: their companies, and the other people linked to each of those.</summary>
    Task<RelationshipNetworkDto> ContactNetworkAsync(Guid contactId, CancellationToken ct = default);
}

public interface IOpportunityService
{
    Task<PagedResult<OpportunityListItemDto>> ListAsync(OpportunityFilters filters, CancellationToken ct = default);
    Task<OpportunityTabCounts> CountsAsync(OpportunityFilters filters, CancellationToken ct = default);
    Task<OpportunityDto> GetAsync(Guid id, CancellationToken ct = default);
    Task<OpportunityDto> CreateAsync(CreateOpportunityRequest request, CancellationToken ct = default);
    Task<OpportunityDto> UpdateAsync(Guid id, UpdateOpportunityRequest request, CancellationToken ct = default);
    Task DeleteAsync(Guid id, CancellationToken ct = default);
    Task<OpportunityDto> MoveStageAsync(Guid id, MoveStageRequest request, CancellationToken ct = default);
    Task<OpportunityDto> UpdateNextStepAsync(Guid id, UpdateNextStepRequest request, CancellationToken ct = default);
    Task<OpportunityDto> SetCommitteeAsync(Guid id, UpdateCommitteeRequest request, CancellationToken ct = default);

    /// <summary>
    /// Gives a deal that has no customer yet one: creates or links the account, links its people and
    /// re-points the deal's history at the customer, all inside one transaction.
    /// </summary>
    Task<ConvertOpportunityResult> ConvertToCustomerAsync(Guid id, ConvertOpportunityRequest request,
        CancellationToken ct = default);

    Task<PipelineBoardDto> BoardAsync(OpportunityFilters filters, CancellationToken ct = default);
}

public interface ICallService
{
    Task<PagedResult<CallListItemDto>> ListAsync(CallFilters filters, CancellationToken ct = default);
    Task<CallBucketCounts> CountsAsync(CancellationToken ct = default);
    Task<CallDto> GetAsync(Guid id, CancellationToken ct = default);
    Task<CallDto> ScheduleAsync(ScheduleCallRequest request, CancellationToken ct = default);
    Task<CallDto> UpdateAsync(Guid id, UpdateCallRequest request, CancellationToken ct = default);
    Task<CallDto> CompleteAsync(Guid id, CompleteCallRequest request, CancellationToken ct = default);
    Task<CallDto> CancelAsync(Guid id, CancelCallRequest request, CancellationToken ct = default);
    Task<CallDto> MarkMissedAsync(Guid id, CancellationToken ct = default);
    Task DeleteAsync(Guid id, CancellationToken ct = default);
    Task<ActivityAgendaDto> AgendaAsync(DateOnly? dayUtc, CancellationToken ct = default);
}

public interface ITaskService
{
    Task<PagedResult<TaskDto>> ListAsync(TaskFilters filters, CancellationToken ct = default);
    Task<TaskDto> GetAsync(Guid id, CancellationToken ct = default);
    Task<TaskDto> CreateAsync(CreateTaskRequest request, CancellationToken ct = default);
    Task<TaskDto> UpdateAsync(Guid id, UpdateTaskRequest request, CancellationToken ct = default);
    Task<TaskDto> CompleteAsync(Guid id, CancellationToken ct = default);
    Task<TaskDto> ReopenAsync(Guid id, CancellationToken ct = default);
    Task DeleteAsync(Guid id, CancellationToken ct = default);
}

public interface INoteService
{
    Task<IReadOnlyList<NoteDto>> ListForAsync(Guid? leadId, Guid? accountId, Guid? contactId, Guid? opportunityId,
        CancellationToken ct = default);
    Task<NoteDto> CreateAsync(CreateNoteRequest request, CancellationToken ct = default);
    Task<NoteDto> UpdateAsync(Guid id, CreateNoteRequest request, CancellationToken ct = default);
    Task DeleteAsync(Guid id, CancellationToken ct = default);
}

public interface IActivityService
{
    Task<ActivityFeedDto> FeedAsync(ActivityFilters filters, CancellationToken ct = default);
    Task<IReadOnlyList<ActivityDto>> TimelineAsync(string entityKind, Guid id, int take = 50,
        CancellationToken ct = default);
    Task<ActivityDto> AddAsync(CreateActivityRequest request, CancellationToken ct = default);
}

public interface IDashboardService
{
    Task<DashboardDto> GetAsync(DateRange? range, CancellationToken ct = default);
}

public record DateRange(DateTime FromUtc, DateTime ToUtc)
{
    public static DateRange ThisMonthUtc(DateTime nowUtc)
    {
        var first = new DateTime(nowUtc.Year, nowUtc.Month, 1, 0, 0, 0, DateTimeKind.Utc);
        return new DateRange(first, first.AddMonths(1));
    }
}

public interface IReportService
{
    Task<ReportSummaryDto> SummaryAsync(ReportQuery query, CancellationToken ct = default);
    Task<IReadOnlyList<LeadsBySourceReportDto>> LeadsBySourceAsync(ReportQuery query, CancellationToken ct = default);
    Task<IReadOnlyList<StageDistributionReportDto>> OpportunitiesByStageAsync(ReportQuery query, CancellationToken ct = default);
    Task<IReadOnlyList<SalespersonPerformanceDto>> TeamPerformanceAsync(ReportQuery query, CancellationToken ct = default);
    Task<CallActivityReportDto> CallActivityAsync(ReportQuery query, CancellationToken ct = default);
    Task<ConversionFunnelDto> FunnelAsync(ReportQuery query, CancellationToken ct = default);
    Task<WonLostReportDto> WonLostAsync(ReportQuery query, CancellationToken ct = default);
    Task<ExportResult> ExportAsync(string reportKind, ReportQuery query, ExportFormat format, CancellationToken ct = default);
}

public record ExportResult(string FileName, string ContentType, byte[] Content);

public interface ISettingsService
{
    Task<WorkspaceSettingsDto> GetWorkspaceAsync(CancellationToken ct = default);
    Task<WorkspaceSettingsDto> UpdateWorkspaceAsync(UpdateWorkspaceSettingsRequest request, CancellationToken ct = default);
    Task<MoneyContextDto> GetMoneyContextAsync(CancellationToken ct = default);

    /// <summary>Reads the rate feed now and makes its numbers the workspace rates. Needs settings.manage.</summary>
    Task<FxRefreshResultDto> RefreshRatesAsync(CancellationToken ct = default);

    /// <summary>Stores where rates come from and whether the worker may refresh them unattended.</summary>
    Task<MoneyContextDto> UpdateRatesAsync(UpdateRatesRequest request, CancellationToken ct = default);
    Task<IReadOnlyList<PipelineStageDto>> ListStagesAsync(CancellationToken ct = default);
    Task<PipelineStageDto> CreateStageAsync(UpsertPipelineStageRequest request, CancellationToken ct = default);
    Task<PipelineStageDto> UpdateStageAsync(Guid id, UpsertPipelineStageRequest request, CancellationToken ct = default);
    Task DeleteStageAsync(Guid id, CancellationToken ct = default);
    Task ReorderStagesAsync(IReadOnlyList<Guid> stageIdsInOrder, CancellationToken ct = default);
    Task<IReadOnlyList<LeadSourceDto>> ListSourcesAsync(CancellationToken ct = default);
    Task<LeadSourceDto> CreateSourceAsync(UpsertLeadSourceRequest request, CancellationToken ct = default);
    Task<LeadSourceDto> UpdateSourceAsync(Guid id, UpsertLeadSourceRequest request, CancellationToken ct = default);
    Task DeleteSourceAsync(Guid id, CancellationToken ct = default);
    Task<IReadOnlyList<CurrencyDto>> ListCurrenciesAsync(CancellationToken ct = default);
    Task<CurrencyDto> UpsertCurrencyAsync(UpsertCurrencyRequest request, CancellationToken ct = default);
    Task DeleteCurrencyAsync(string code, CancellationToken ct = default);
}

/// <summary>
/// API keys for machine callers, managed by whoever may change the settings. Creating one is the only call that
/// answers with the secret; the server keeps just its fingerprint, so a list can be read safely.
/// </summary>
public interface IApiKeyService
{
    Task<IReadOnlyList<ApiKeyDto>> ListAsync(CancellationToken ct = default);
    Task<CreatedApiKeyDto> CreateAsync(CreateApiKeyRequest request, string? ipAddress, CancellationToken ct = default);
    Task RevokeAsync(Guid id, CancellationToken ct = default);
}

public interface IWebhookService
{
    /// <summary>The events Orbit pushes, with the labels the screen offers. Nothing here is invented by the page.</summary>
    Task<IReadOnlyList<WebhookEventOptionDto>> CatalogAsync(CancellationToken ct = default);
    Task<IReadOnlyList<WebhookEndpointDto>> ListAsync(CancellationToken ct = default);
    Task<CreatedWebhookEndpointDto> CreateAsync(UpsertWebhookEndpointRequest request, CancellationToken ct = default);
    Task<WebhookEndpointDto> UpdateAsync(Guid id, UpsertWebhookEndpointRequest request, CancellationToken ct = default);
    Task<CreatedWebhookEndpointDto> RotateSecretAsync(Guid id, CancellationToken ct = default);
    Task DeleteAsync(Guid id, CancellationToken ct = default);

    /// <summary>Queues a ping and posts it now, so «تست ارسال» answers with the real receiver response.</summary>
    Task<WebhookDeliveryDto> TestAsync(Guid id, CancellationToken ct = default);
    Task<IReadOnlyList<WebhookDeliveryDto>> DeliveriesAsync(Guid id, int take = 50, CancellationToken ct = default);
    Task<WebhookDeliveryDto> ResendAsync(Guid deliveryId, CancellationToken ct = default);
}

public interface ITeamService
{
    Task<IReadOnlyList<TeamMemberDto>> ListAsync(bool includeInactive = false, CancellationToken ct = default);
    Task<TeamMemberDto> CreateAsync(UpsertTeamMemberRequest request, CancellationToken ct = default);
    Task<TeamMemberDto> UpdateAsync(Guid id, UpsertTeamMemberRequest request, CancellationToken ct = default);
    Task<TeamMemberDto> SetRoleAsync(Guid id, UserRole role, CancellationToken ct = default);
    Task DeleteAsync(Guid id, CancellationToken ct = default);
    Task<IReadOnlyList<AuditLogDto>> AuditAsync(AuditLogFilters filters, CancellationToken ct = default);
}

public interface IAttachmentService
{
    Task<IReadOnlyList<AttachmentDto>> ListForAsync(Guid? leadId, Guid? accountId, Guid? contactId,
        Guid? opportunityId, CancellationToken ct = default);
    Task<AttachmentDto> UploadAsync(Guid? leadId, Guid? accountId, Guid? contactId, Guid? opportunityId,
        string fileName, string contentType, Stream content, CancellationToken ct = default);
    Task<(AttachmentDto Meta, Stream Content)> OpenAsync(Guid id, CancellationToken ct = default);
    Task DeleteAsync(Guid id, CancellationToken ct = default);
}

public interface IAuthService
{
    Task<LoginResponseDto> LoginAsync(LoginRequest request, string ipAddress, CancellationToken ct = default);
    Task<LoginResponseDto> RefreshAsync(string refreshToken, string ipAddress, CancellationToken ct = default);
    Task LogoutAsync(string refreshToken, CancellationToken ct = default);
    Task<AuthUserDto> MeAsync(Guid userId, CancellationToken ct = default);
    Task ChangePasswordAsync(Guid userId, ChangePasswordRequest request, CancellationToken ct = default);

    /// <summary>
    /// Whether this deployment is a demo, read without a session. The login screen has to know before it can
    /// tell a visitor that a password is not needed, so this is the one piece of server configuration a
    /// signed-out client is allowed to ask for.
    /// </summary>
    Task<AuthInfoDto> InfoAsync(CancellationToken ct = default);
}

public interface IGlobalSearchService
{
    Task<GlobalSearchDto> SearchAsync(string query, int take = 5, CancellationToken ct = default);
}

/// <summary>
/// The cloud phone system: its connection settings, the call detail records it reports, the audio it
/// holds and the outbound actions Orbit can ask it to take. Every provider call goes through this one
/// seam so the UI never talks to Telefonchy directly and the token never leaves the server.
/// </summary>
public interface ITelefonchyService
{
    Task<TelefonchyStatusDto> GetStatusAsync(CancellationToken ct = default);
    Task<TelefonchyStatusDto> UpdateAsync(UpdateTelefonchySettingsRequest request, CancellationToken ct = default);
    Task<TelefonchyConnectionTestDto> TestConnectionAsync(CancellationToken ct = default);
    Task<TelefonchyOverviewDto> OverviewAsync(CancellationToken ct = default);

    Task<PagedResult<TelefonchyCallDto>> ListCallsAsync(TelefonchyCallFilters filters,
        CancellationToken ct = default);

    Task<TelefonchyCallDetailDto> GetCallAsync(Guid id, CancellationToken ct = default);
    Task<TelefonchyCallDetailDto> LinkAsync(Guid id, LinkTelefonchyCallRequest request,
        CancellationToken ct = default);
    Task<(string FileName, string ContentType, Stream Content)> OpenRecordingAsync(Guid id,
        CancellationToken ct = default);
    Task<TelefonchyCallDetailDto> FetchRecordingAsync(Guid id, CancellationToken ct = default);
    Task<TelefonchyCallDetailDto> RequestAnalysisAsync(Guid id, CancellationToken ct = default);
    Task<TelefonchyCallDetailDto> RefreshAnalysisAsync(Guid id, CancellationToken ct = default);

    Task<TelefonchySyncResultDto> SyncCallsAsync(CancellationToken ct = default);
    Task<TelefonchySyncResultDto> SyncDirectoryAsync(CancellationToken ct = default);

    Task<PagedResult<TelefonchyEventDto>> ListEventsAsync(TelefonchyEventFilters filters,
        CancellationToken ct = default);

    Task<IReadOnlyList<TelefonchyVoicemailDto>> ListVoicemailsAsync(CancellationToken ct = default);
    Task<TelefonchyVoicemailDto> FetchVoicemailAsync(string fileId, CancellationToken ct = default);
    Task<TelefonchyVoicemailDto> MarkVoicemailHeardAsync(Guid id, CancellationToken ct = default);
    Task<(TelefonchyVoicemailDto Meta, Stream Content)> OpenVoicemailAsync(Guid id,
        CancellationToken ct = default);

    Task<TelefonchySmartCallDto> ClickToCallAsync(TelefonchyClickToCallRequest request,
        CancellationToken ct = default);
    Task<TelefonchySmartCallDto> RefreshSmartCallAsync(Guid id, CancellationToken ct = default);
    Task<IReadOnlyList<TelefonchySmartCallDto>> RecentSmartCallsAsync(CancellationToken ct = default);

    Task<IReadOnlyList<TelefonchyProvinceDto>> CitiesAsync(CancellationToken ct = default);
    Task<TelefonchyServerTimeDto> ServerTimeAsync(CancellationToken ct = default);
    Task AssignExtensionAsync(string number, Guid? userId, CancellationToken ct = default);
}

/// <summary>
/// Applies a webhook body the provider pushed. Runs with no signed-in user, so it never reaches the
/// permission or data-scope helpers the screen-facing service uses.
/// </summary>
public interface ITelefonchyIngestor
{
    Task<TelefonchyIngestResultDto> IngestAsync(TelefonchyEventKind kind, string payloadJson, string? remoteIp,
        CancellationToken ct = default);
}

/// <summary>
/// SMS through sms.ir and email through Resend. The two providers are opposite in how status returns —
/// sms.ir has no push webhook so a worker polls it, Resend has no status API so only its signed webhook
/// can move a row — but both land in the same rows here, which is what lets one card show one honest
/// delivery story for a person regardless of how they were contacted.
/// </summary>
public interface IMessagingService
{
    Task<MessagingStatusDto> GetStatusAsync(CancellationToken ct = default);
    Task<MessagingStatusDto> UpdateAsync(UpdateMessagingSettingsRequest request, CancellationToken ct = default);

    /// <summary>What a composer may offer on this card, with no credential material in it.</summary>
    Task<MessagingAvailabilityDto> AvailabilityAsync(CancellationToken ct = default);

    /// <summary>Checks that the key works and owns the configured line, without sending anything.</summary>
    Task<MessagingTestResultDto> TestSmsAsync(CancellationToken ct = default);

    /// <summary>Checks the key and lists the domains that are verified for sending.</summary>
    Task<MessagingTestResultDto> TestEmailAsync(CancellationToken ct = default);

    /// <summary>Creates or repairs the Resend webhook and stores the signing secret it returns.</summary>
    Task<MessagingStatusDto> SyncEmailWebhookAsync(CancellationToken ct = default);

    /// <summary>Segment count and cost before a single row is written.</summary>
    Task<MessagePreviewDto> PreviewAsync(SendMessageRequest request, CancellationToken ct = default);

    Task<SendMessageResultDto> SendAsync(SendMessageRequest request, CancellationToken ct = default);
    Task<SendMessageResultDto> SendBulkAsync(SendBulkMessageRequest request, CancellationToken ct = default);

    Task<PagedResult<OutboundMessageDto>> ListAsync(MessageFilters filters, CancellationToken ct = default);
    Task<MessageCountersDto> CountersAsync(MessageFilters filters, CancellationToken ct = default);
    Task<OutboundMessageDetailDto> GetAsync(Guid id, CancellationToken ct = default);

    /// <summary>
    /// Asks the provider again now, instead of waiting for the next worker pass. SMS only: a Resend email
    /// has no status endpoint, so refreshing one can only ever re-read the webhook history.
    /// </summary>
    Task<OutboundMessageDetailDto> RefreshStatusAsync(Guid id, CancellationToken ct = default);

    /// <summary>Withdraw a scheduled send. Possible for an SMS pack before it releases; never for an email.</summary>
    Task<OutboundMessageDto> CancelAsync(Guid id, CancellationToken ct = default);
}

/// <summary>
/// Applies a signed Resend push. Same reasoning as <see cref="ITelefonchyIngestor"/>: there is no user in
/// the request, so signature verification replaces authentication and no permission helper runs.
/// </summary>
public interface IMessagingIngestor
{
    Task<MessageIngestResultDto> IngestEmailAsync(EmailWebhookEnvelope envelope, CancellationToken ct = default);
}

/// <summary>Turns an amount in one currency into the workspace default currency.</summary>
public interface IMoneyConverter
{
    string DefaultCurrencyCode { get; }
    decimal ToDefault(decimal amount, string currencyCode);
    decimal ToDefaultWeighted(decimal amount, int probability, string currencyCode);
    decimal Convert(decimal amount, string fromCode, string toCode);
    CurrencyDto? Find(string code);
}
