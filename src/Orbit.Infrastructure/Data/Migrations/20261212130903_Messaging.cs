using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Orbit.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class Messaging : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "MessagingSettings",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false),
                    SmsEnabled = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    SmsBaseUrl = table.Column<string>(type: "varchar(300)", maxLength: 300, nullable: false),
                    SmsApiKey = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: true),
                    SmsLineNumber = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: true),
                    LastSmsStatusAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    EmailEnabled = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    EmailBaseUrl = table.Column<string>(type: "varchar(300)", maxLength: 300, nullable: false),
                    EmailApiKey = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: true),
                    EmailFrom = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: true),
                    EmailReplyTo = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: true),
                    EmailWebhookId = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: true),
                    EmailWebhookSecret = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: true),
                    EmailWebhookUrl = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: true),
                    PublicBaseUrl = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: true),
                    LastError = table.Column<string>(type: "varchar(1000)", maxLength: 1000, nullable: true),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MessagingSettings", x => x.Id);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "OutboundMessages",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false),
                    BatchId = table.Column<Guid>(type: "char(36)", nullable: false),
                    Channel = table.Column<int>(type: "int", nullable: false),
                    State = table.Column<int>(type: "int", nullable: false),
                    Recipient = table.Column<string>(type: "varchar(120)", maxLength: 120, nullable: false),
                    RecipientName = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: true),
                    Subject = table.Column<string>(type: "varchar(300)", maxLength: 300, nullable: true),
                    Body = table.Column<string>(type: "text", nullable: false),
                    Html = table.Column<string>(type: "text", nullable: true),
                    Sender = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: true),
                    ProviderMessageId = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: true),
                    ProviderBatchId = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: true),
                    ProviderStateCode = table.Column<int>(type: "int", nullable: true),
                    ProviderStateName = table.Column<string>(type: "varchar(60)", maxLength: 60, nullable: true),
                    Cost = table.Column<decimal>(type: "decimal(18,4)", nullable: true),
                    ScheduledAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    SubmittedAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    DeliveredAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    Attempts = table.Column<int>(type: "int", nullable: false),
                    NextAttemptAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    LastErrorCode = table.Column<string>(type: "varchar(60)", maxLength: 60, nullable: true),
                    LastError = table.Column<string>(type: "varchar(1000)", maxLength: 1000, nullable: true),
                    LeadId = table.Column<Guid>(type: "char(36)", nullable: true),
                    AccountId = table.Column<Guid>(type: "char(36)", nullable: true),
                    ContactId = table.Column<Guid>(type: "char(36)", nullable: true),
                    OpportunityId = table.Column<Guid>(type: "char(36)", nullable: true),
                    OwnerId = table.Column<Guid>(type: "char(36)", nullable: false),
                    CreatedById = table.Column<Guid>(type: "char(36)", nullable: true),
                    ActivityId = table.Column<Guid>(type: "char(36)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OutboundMessages", x => x.Id);
                    table.ForeignKey(
                        name: "FK_OutboundMessages_Accounts_AccountId",
                        column: x => x.AccountId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_OutboundMessages_Activities_ActivityId",
                        column: x => x.ActivityId,
                        principalTable: "Activities",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_OutboundMessages_Contacts_ContactId",
                        column: x => x.ContactId,
                        principalTable: "Contacts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_OutboundMessages_Leads_LeadId",
                        column: x => x.LeadId,
                        principalTable: "Leads",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_OutboundMessages_Opportunities_OpportunityId",
                        column: x => x.OpportunityId,
                        principalTable: "Opportunities",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_OutboundMessages_Users_CreatedById",
                        column: x => x.CreatedById,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_OutboundMessages_Users_OwnerId",
                        column: x => x.OwnerId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "OutboundMessageEvents",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false),
                    MessageId = table.Column<Guid>(type: "char(36)", nullable: false),
                    Source = table.Column<int>(type: "int", nullable: false),
                    State = table.Column<int>(type: "int", nullable: false),
                    EventName = table.Column<string>(type: "varchar(60)", maxLength: 60, nullable: false),
                    ProviderStateCode = table.Column<int>(type: "int", nullable: true),
                    OccurredAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    ReceivedAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    Detail = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: true),
                    DedupKey = table.Column<string>(type: "varchar(120)", maxLength: 120, nullable: true),
                    Payload = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OutboundMessageEvents", x => x.Id);
                    table.ForeignKey(
                        name: "FK_OutboundMessageEvents_OutboundMessages_MessageId",
                        column: x => x.MessageId,
                        principalTable: "OutboundMessages",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_OutboundMessageEvents_DedupKey",
                table: "OutboundMessageEvents",
                column: "DedupKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_OutboundMessageEvents_MessageId_ReceivedAtUtc",
                table: "OutboundMessageEvents",
                columns: new[] { "MessageId", "ReceivedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_OutboundMessages_AccountId_CreatedAtUtc",
                table: "OutboundMessages",
                columns: new[] { "AccountId", "CreatedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_OutboundMessages_ActivityId",
                table: "OutboundMessages",
                column: "ActivityId");

            migrationBuilder.CreateIndex(
                name: "IX_OutboundMessages_BatchId",
                table: "OutboundMessages",
                column: "BatchId");

            migrationBuilder.CreateIndex(
                name: "IX_OutboundMessages_Channel_State",
                table: "OutboundMessages",
                columns: new[] { "Channel", "State" });

            migrationBuilder.CreateIndex(
                name: "IX_OutboundMessages_ContactId_CreatedAtUtc",
                table: "OutboundMessages",
                columns: new[] { "ContactId", "CreatedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_OutboundMessages_CreatedById",
                table: "OutboundMessages",
                column: "CreatedById");

            migrationBuilder.CreateIndex(
                name: "IX_OutboundMessages_LeadId_CreatedAtUtc",
                table: "OutboundMessages",
                columns: new[] { "LeadId", "CreatedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_OutboundMessages_OpportunityId_CreatedAtUtc",
                table: "OutboundMessages",
                columns: new[] { "OpportunityId", "CreatedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_OutboundMessages_OwnerId_CreatedAtUtc",
                table: "OutboundMessages",
                columns: new[] { "OwnerId", "CreatedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_OutboundMessages_ProviderMessageId",
                table: "OutboundMessages",
                column: "ProviderMessageId");

            migrationBuilder.CreateIndex(
                name: "IX_OutboundMessages_State_NextAttemptAtUtc",
                table: "OutboundMessages",
                columns: new[] { "State", "NextAttemptAtUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "MessagingSettings");

            migrationBuilder.DropTable(
                name: "OutboundMessageEvents");

            migrationBuilder.DropTable(
                name: "OutboundMessages");
        }
    }
}
