using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Orbit.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class TelefonchyIntegration : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "TelefonchyCalls",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false),
                    Cuid = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false),
                    RowId = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: true),
                    ObjectId = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: true),
                    ServiceId = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: true),
                    ServerNode = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: true),
                    DirectionRaw = table.Column<string>(type: "varchar(16)", maxLength: 16, nullable: true),
                    StatusRaw = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: true),
                    SourceNumber = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: true),
                    DestNumber = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: true),
                    TrunkNumber = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: true),
                    TrunkId = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: true),
                    ExtenNumber = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: true),
                    ExtenName = table.Column<string>(type: "varchar(160)", maxLength: 160, nullable: true),
                    WaitSeconds = table.Column<int>(type: "int", nullable: true),
                    TalkSeconds = table.Column<int>(type: "int", nullable: true),
                    RingAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    StartedAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    EndedAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    ProviderNote = table.Column<string>(type: "varchar(1000)", maxLength: 1000, nullable: true),
                    FileId = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: true),
                    FileName = table.Column<string>(type: "varchar(255)", maxLength: 255, nullable: true),
                    RecordId = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: true),
                    SourceContactName = table.Column<string>(type: "varchar(160)", maxLength: 160, nullable: true),
                    DestContactName = table.Column<string>(type: "varchar(160)", maxLength: 160, nullable: true),
                    Origin = table.Column<int>(type: "int", nullable: false),
                    ReceivedAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    RawJson = table.Column<string>(type: "longtext", nullable: true),
                    MatchState = table.Column<int>(type: "int", nullable: false),
                    MatchedAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    OwnerId = table.Column<Guid>(type: "char(36)", nullable: false),
                    LeadId = table.Column<Guid>(type: "char(36)", nullable: true),
                    AccountId = table.Column<Guid>(type: "char(36)", nullable: true),
                    ContactId = table.Column<Guid>(type: "char(36)", nullable: true),
                    OpportunityId = table.Column<Guid>(type: "char(36)", nullable: true),
                    CallId = table.Column<Guid>(type: "char(36)", nullable: true),
                    RecordingState = table.Column<int>(type: "int", nullable: false),
                    RecordingPath = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: true),
                    RecordingContentType = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: true),
                    RecordingBytes = table.Column<long>(type: "bigint", nullable: true),
                    RecordingFetchedAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    AnalysisState = table.Column<int>(type: "int", nullable: false),
                    AnalysisStatusRaw = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: true),
                    AnalysisProgress = table.Column<int>(type: "int", nullable: true),
                    AnalysisSummary = table.Column<string>(type: "varchar(2000)", maxLength: 2000, nullable: true),
                    AnalysisOutcome = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: true),
                    AnalysisSentiment = table.Column<string>(type: "varchar(1000)", maxLength: 1000, nullable: true),
                    AnalysisRequestedAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    AnalysisCompletedAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    AnalysisJson = table.Column<string>(type: "longtext", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TelefonchyCalls", x => x.Id);
                    table.ForeignKey(
                        name: "FK_TelefonchyCalls_Accounts_AccountId",
                        column: x => x.AccountId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_TelefonchyCalls_Calls_CallId",
                        column: x => x.CallId,
                        principalTable: "Calls",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_TelefonchyCalls_Contacts_ContactId",
                        column: x => x.ContactId,
                        principalTable: "Contacts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_TelefonchyCalls_Leads_LeadId",
                        column: x => x.LeadId,
                        principalTable: "Leads",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_TelefonchyCalls_Opportunities_OpportunityId",
                        column: x => x.OpportunityId,
                        principalTable: "Opportunities",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_TelefonchyCalls_Users_OwnerId",
                        column: x => x.OwnerId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "TelefonchyExtensions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false),
                    ServiceId = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false),
                    Number = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false),
                    Name = table.Column<string>(type: "varchar(160)", maxLength: 160, nullable: true),
                    UserId = table.Column<Guid>(type: "char(36)", nullable: true),
                    RefreshedAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TelefonchyExtensions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_TelefonchyExtensions_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "TelefonchyLines",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false),
                    ServiceId = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false),
                    Number = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false),
                    TrunkId = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: true),
                    CreditValue = table.Column<long>(type: "bigint", nullable: true),
                    CreditExpiresAt = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: true),
                    RefreshedAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TelefonchyLines", x => x.Id);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "TelefonchyOperators",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false),
                    ServiceId = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false),
                    Exten = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false),
                    Name = table.Column<string>(type: "varchar(160)", maxLength: 160, nullable: true),
                    State = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false),
                    StateLabel = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: true),
                    IsOnline = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    StateChangedAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    RefreshedAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TelefonchyOperators", x => x.Id);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "TelefonchySettings",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false),
                    Enabled = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    BaseUrl = table.Column<string>(type: "varchar(300)", maxLength: 300, nullable: false),
                    Token = table.Column<string>(type: "varchar(300)", maxLength: 300, nullable: true),
                    ServiceId = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: true),
                    WebhookSecret = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false),
                    TimeZoneId = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false),
                    AutoLogCalls = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    AutoMatchByPhone = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    FetchRecordings = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    DefaultOwnerId = table.Column<Guid>(type: "char(36)", nullable: true),
                    SyncIntervalMinutes = table.Column<int>(type: "int", nullable: false),
                    LastCallSyncAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    LastOperatorSyncAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    LastWebhookAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    LastError = table.Column<string>(type: "varchar(1000)", maxLength: 1000, nullable: true),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TelefonchySettings", x => x.Id);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "TelefonchySmartCalls",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false),
                    RequestId = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false),
                    OriginatedCallId = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: true),
                    Cuid = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: true),
                    ServiceId = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false),
                    Exten = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false),
                    Destination = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false),
                    CallStatus = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false),
                    FailureReason = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: true),
                    CreatedById = table.Column<Guid>(type: "char(36)", nullable: false),
                    LeadId = table.Column<Guid>(type: "char(36)", nullable: true),
                    AccountId = table.Column<Guid>(type: "char(36)", nullable: true),
                    ContactId = table.Column<Guid>(type: "char(36)", nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TelefonchySmartCalls", x => x.Id);
                    table.ForeignKey(
                        name: "FK_TelefonchySmartCalls_Accounts_AccountId",
                        column: x => x.AccountId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_TelefonchySmartCalls_Contacts_ContactId",
                        column: x => x.ContactId,
                        principalTable: "Contacts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_TelefonchySmartCalls_Leads_LeadId",
                        column: x => x.LeadId,
                        principalTable: "Leads",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_TelefonchySmartCalls_Users_CreatedById",
                        column: x => x.CreatedById,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "TelefonchyVoicemails",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false),
                    FileId = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false),
                    Cuid = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: true),
                    StoragePath = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: false),
                    ContentType = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false),
                    SizeBytes = table.Column<long>(type: "bigint", nullable: false),
                    FetchedAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    IsHeard = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    HeardAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    FetchedById = table.Column<Guid>(type: "char(36)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TelefonchyVoicemails", x => x.Id);
                    table.ForeignKey(
                        name: "FK_TelefonchyVoicemails_Users_FetchedById",
                        column: x => x.FetchedById,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "TelefonchyEvents",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false),
                    Kind = table.Column<int>(type: "int", nullable: false),
                    DedupeKey = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: false),
                    EventName = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: true),
                    Cuid = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: true),
                    SourceNumber = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: true),
                    DestNumber = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: true),
                    IvrDigits = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: true),
                    PayloadJson = table.Column<string>(type: "longtext", nullable: false),
                    ReceivedAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    State = table.Column<int>(type: "int", nullable: false),
                    Error = table.Column<string>(type: "varchar(1000)", maxLength: 1000, nullable: true),
                    RemoteIp = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: true),
                    CallRowId = table.Column<Guid>(type: "char(36)", nullable: true),
                    ContactId = table.Column<Guid>(type: "char(36)", nullable: true),
                    AccountId = table.Column<Guid>(type: "char(36)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TelefonchyEvents", x => x.Id);
                    table.ForeignKey(
                        name: "FK_TelefonchyEvents_Accounts_AccountId",
                        column: x => x.AccountId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_TelefonchyEvents_Contacts_ContactId",
                        column: x => x.ContactId,
                        principalTable: "Contacts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_TelefonchyEvents_TelefonchyCalls_CallRowId",
                        column: x => x.CallRowId,
                        principalTable: "TelefonchyCalls",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_TelefonchyCalls_AccountId",
                table: "TelefonchyCalls",
                column: "AccountId");

            migrationBuilder.CreateIndex(
                name: "IX_TelefonchyCalls_CallId",
                table: "TelefonchyCalls",
                column: "CallId");

            migrationBuilder.CreateIndex(
                name: "IX_TelefonchyCalls_ContactId",
                table: "TelefonchyCalls",
                column: "ContactId");

            migrationBuilder.CreateIndex(
                name: "IX_TelefonchyCalls_Cuid",
                table: "TelefonchyCalls",
                column: "Cuid",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_TelefonchyCalls_DestNumber",
                table: "TelefonchyCalls",
                column: "DestNumber");

            migrationBuilder.CreateIndex(
                name: "IX_TelefonchyCalls_ExtenNumber",
                table: "TelefonchyCalls",
                column: "ExtenNumber");

            migrationBuilder.CreateIndex(
                name: "IX_TelefonchyCalls_LeadId",
                table: "TelefonchyCalls",
                column: "LeadId");

            migrationBuilder.CreateIndex(
                name: "IX_TelefonchyCalls_OpportunityId",
                table: "TelefonchyCalls",
                column: "OpportunityId");

            migrationBuilder.CreateIndex(
                name: "IX_TelefonchyCalls_OwnerId_MatchState",
                table: "TelefonchyCalls",
                columns: new[] { "OwnerId", "MatchState" });

            migrationBuilder.CreateIndex(
                name: "IX_TelefonchyCalls_ReceivedAtUtc",
                table: "TelefonchyCalls",
                column: "ReceivedAtUtc");

            migrationBuilder.CreateIndex(
                name: "IX_TelefonchyCalls_SourceNumber",
                table: "TelefonchyCalls",
                column: "SourceNumber");

            migrationBuilder.CreateIndex(
                name: "IX_TelefonchyCalls_StartedAtUtc",
                table: "TelefonchyCalls",
                column: "StartedAtUtc");

            migrationBuilder.CreateIndex(
                name: "IX_TelefonchyCalls_StatusRaw",
                table: "TelefonchyCalls",
                column: "StatusRaw");

            migrationBuilder.CreateIndex(
                name: "IX_TelefonchyEvents_AccountId",
                table: "TelefonchyEvents",
                column: "AccountId");

            migrationBuilder.CreateIndex(
                name: "IX_TelefonchyEvents_CallRowId",
                table: "TelefonchyEvents",
                column: "CallRowId");

            migrationBuilder.CreateIndex(
                name: "IX_TelefonchyEvents_ContactId",
                table: "TelefonchyEvents",
                column: "ContactId");

            migrationBuilder.CreateIndex(
                name: "IX_TelefonchyEvents_Cuid",
                table: "TelefonchyEvents",
                column: "Cuid");

            migrationBuilder.CreateIndex(
                name: "IX_TelefonchyEvents_DedupeKey",
                table: "TelefonchyEvents",
                column: "DedupeKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_TelefonchyEvents_Kind_State",
                table: "TelefonchyEvents",
                columns: new[] { "Kind", "State" });

            migrationBuilder.CreateIndex(
                name: "IX_TelefonchyEvents_ReceivedAtUtc",
                table: "TelefonchyEvents",
                column: "ReceivedAtUtc");

            migrationBuilder.CreateIndex(
                name: "IX_TelefonchyExtensions_ServiceId_Number",
                table: "TelefonchyExtensions",
                columns: new[] { "ServiceId", "Number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_TelefonchyExtensions_UserId",
                table: "TelefonchyExtensions",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_TelefonchyLines_RefreshedAtUtc",
                table: "TelefonchyLines",
                column: "RefreshedAtUtc");

            migrationBuilder.CreateIndex(
                name: "IX_TelefonchyLines_ServiceId_Number",
                table: "TelefonchyLines",
                columns: new[] { "ServiceId", "Number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_TelefonchyOperators_IsOnline",
                table: "TelefonchyOperators",
                column: "IsOnline");

            migrationBuilder.CreateIndex(
                name: "IX_TelefonchyOperators_ServiceId_Exten",
                table: "TelefonchyOperators",
                columns: new[] { "ServiceId", "Exten" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_TelefonchySmartCalls_AccountId",
                table: "TelefonchySmartCalls",
                column: "AccountId");

            migrationBuilder.CreateIndex(
                name: "IX_TelefonchySmartCalls_ContactId",
                table: "TelefonchySmartCalls",
                column: "ContactId");

            migrationBuilder.CreateIndex(
                name: "IX_TelefonchySmartCalls_CreatedAtUtc",
                table: "TelefonchySmartCalls",
                column: "CreatedAtUtc");

            migrationBuilder.CreateIndex(
                name: "IX_TelefonchySmartCalls_CreatedById",
                table: "TelefonchySmartCalls",
                column: "CreatedById");

            migrationBuilder.CreateIndex(
                name: "IX_TelefonchySmartCalls_Cuid",
                table: "TelefonchySmartCalls",
                column: "Cuid");

            migrationBuilder.CreateIndex(
                name: "IX_TelefonchySmartCalls_LeadId",
                table: "TelefonchySmartCalls",
                column: "LeadId");

            migrationBuilder.CreateIndex(
                name: "IX_TelefonchySmartCalls_RequestId",
                table: "TelefonchySmartCalls",
                column: "RequestId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_TelefonchyVoicemails_Cuid",
                table: "TelefonchyVoicemails",
                column: "Cuid");

            migrationBuilder.CreateIndex(
                name: "IX_TelefonchyVoicemails_FetchedAtUtc",
                table: "TelefonchyVoicemails",
                column: "FetchedAtUtc");

            migrationBuilder.CreateIndex(
                name: "IX_TelefonchyVoicemails_FetchedById",
                table: "TelefonchyVoicemails",
                column: "FetchedById");

            migrationBuilder.CreateIndex(
                name: "IX_TelefonchyVoicemails_FileId",
                table: "TelefonchyVoicemails",
                column: "FileId",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "TelefonchyEvents");

            migrationBuilder.DropTable(
                name: "TelefonchyExtensions");

            migrationBuilder.DropTable(
                name: "TelefonchyLines");

            migrationBuilder.DropTable(
                name: "TelefonchyOperators");

            migrationBuilder.DropTable(
                name: "TelefonchySettings");

            migrationBuilder.DropTable(
                name: "TelefonchySmartCalls");

            migrationBuilder.DropTable(
                name: "TelefonchyVoicemails");

            migrationBuilder.DropTable(
                name: "TelefonchyCalls");
        }
    }
}
