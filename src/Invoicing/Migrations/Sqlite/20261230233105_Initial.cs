using System;
using Invoicing.Data;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace Invoicing.Migrations.Sqlite
{
    /// <inheritdoc />
    public partial class Initial : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Customers",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Uid = table.Column<Guid>(type: "TEXT", nullable: false),
                    Name = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    IsPerson = table.Column<bool>(type: "INTEGER", nullable: false),
                    CustomerNumber = table.Column<string>(type: "TEXT", maxLength: 40, nullable: true),
                    BusinessId = table.Column<string>(type: "TEXT", maxLength: 50, nullable: true),
                    VatId = table.Column<string>(type: "TEXT", maxLength: 20, nullable: true),
                    ContactPerson = table.Column<string>(type: "TEXT", maxLength: 150, nullable: true),
                    Email = table.Column<string>(type: "TEXT", maxLength: 255, nullable: true),
                    Phone = table.Column<string>(type: "TEXT", maxLength: 50, nullable: true),
                    Address = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    BillingAddress = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    BillingEmail = table.Column<string>(type: "TEXT", maxLength: 255, nullable: true),
                    PaymentTermDays = table.Column<int>(type: "INTEGER", nullable: true),
                    IsActive = table.Column<bool>(type: "INTEGER", nullable: false),
                    IsDemo = table.Column<bool>(type: "INTEGER", nullable: false),
                    Source_App = table.Column<string>(type: "TEXT", maxLength: 40, nullable: true),
                    Source_Id = table.Column<string>(type: "TEXT", maxLength: 80, nullable: true),
                    Source_Title = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    Source_Url = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Customers", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "EndedSessions",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    SessionId = table.Column<string>(type: "TEXT", maxLength: 255, nullable: true),
                    Subject = table.Column<string>(type: "TEXT", maxLength: 255, nullable: true),
                    IssuedAt = table.Column<long>(type: "INTEGER", nullable: false),
                    ExpiresAt = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EndedSessions", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Settings",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false),
                    TimeZoneId = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    PaymentTermDays = table.Column<int>(type: "INTEGER", nullable: false),
                    NumberPrefix = table.Column<string>(type: "TEXT", maxLength: 10, nullable: false),
                    NextNumber = table.Column<long>(type: "INTEGER", nullable: false),
                    LastImportId = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    Seller_Address = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    Seller_Bic = table.Column<string>(type: "TEXT", maxLength: 11, nullable: true),
                    Seller_BusinessId = table.Column<string>(type: "TEXT", maxLength: 50, nullable: true),
                    Seller_Email = table.Column<string>(type: "TEXT", maxLength: 255, nullable: true),
                    Seller_Iban = table.Column<string>(type: "TEXT", maxLength: 34, nullable: true),
                    Seller_Name = table.Column<string>(type: "TEXT", maxLength: 150, nullable: false),
                    Seller_Phone = table.Column<string>(type: "TEXT", maxLength: 50, nullable: true),
                    Seller_Terms = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    Seller_VatId = table.Column<string>(type: "TEXT", maxLength: 20, nullable: true),
                    Seller_VatRegistered = table.Column<bool>(type: "INTEGER", nullable: false),
                    Seller_Website = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Settings", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Users",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    Email = table.Column<string>(type: "TEXT", maxLength: 255, nullable: false),
                    PasswordHash = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    OidcSubject = table.Column<string>(type: "TEXT", maxLength: 255, nullable: true),
                    Role = table.Column<int>(type: "INTEGER", nullable: false),
                    Locale = table.Column<string>(type: "TEXT", maxLength: 5, nullable: false),
                    IsActive = table.Column<bool>(type: "INTEGER", nullable: false),
                    TimeZoneId = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    SecurityStamp = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    FailedLogins = table.Column<int>(type: "INTEGER", nullable: false),
                    LockedUntilUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    LastLoginUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    IsDemo = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Users", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "VatRates",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Rate = table.Column<long>(type: "INTEGER", nullable: false),
                    ValidFrom = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    ValidTo = table.Column<DateOnly>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_VatRates", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "AuditEntries",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Utc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    ActorId = table.Column<int>(type: "INTEGER", nullable: true),
                    ActorName = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    Action = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    SubjectId = table.Column<int>(type: "INTEGER", nullable: true),
                    Target = table.Column<string>(type: "TEXT", maxLength: 60, nullable: true),
                    Detail = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: true),
                    IsDemo = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AuditEntries", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AuditEntries_Users_ActorId",
                        column: x => x.ActorId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "Invoices",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Uid = table.Column<Guid>(type: "TEXT", nullable: false),
                    Kind = table.Column<int>(type: "INTEGER", nullable: false),
                    Status = table.Column<int>(type: "INTEGER", nullable: false),
                    Title = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    Reference = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    Notes = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: true),
                    Language = table.Column<string>(type: "TEXT", maxLength: 5, nullable: false),
                    Currency = table.Column<string>(type: "TEXT", maxLength: 3, nullable: false),
                    PricesIncludeVat = table.Column<bool>(type: "INTEGER", nullable: false),
                    ExemptNote = table.Column<string>(type: "TEXT", maxLength: 300, nullable: true),
                    DeliveryStart = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    DeliveryDate = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    PaymentTermDays = table.Column<int>(type: "INTEGER", nullable: false),
                    CustomerId = table.Column<int>(type: "INTEGER", nullable: true),
                    CreditsId = table.Column<int>(type: "INTEGER", nullable: true),
                    CreditReason = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    Sequence = table.Column<long>(type: "INTEGER", nullable: true),
                    Number = table.Column<string>(type: "TEXT", maxLength: 40, nullable: true),
                    ReferenceNumber = table.Column<string>(type: "TEXT", maxLength: 20, nullable: true),
                    IssueDate = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    DueDate = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    IssuedUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    IssuedById = table.Column<int>(type: "INTEGER", nullable: true),
                    IssuedByName = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    NetTotal = table.Column<long>(type: "INTEGER", nullable: false),
                    VatTotal = table.Column<long>(type: "INTEGER", nullable: false),
                    GrossTotal = table.Column<long>(type: "INTEGER", nullable: false),
                    PaidTotal = table.Column<long>(type: "INTEGER", nullable: false),
                    CreditedTotal = table.Column<long>(type: "INTEGER", nullable: false),
                    Settlement = table.Column<int>(type: "INTEGER", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    CreatedById = table.Column<int>(type: "INTEGER", nullable: true),
                    UpdatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    Version = table.Column<int>(type: "INTEGER", nullable: false),
                    IsDemo = table.Column<bool>(type: "INTEGER", nullable: false),
                    Buyer_Address = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    Buyer_BillingAddress = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    Buyer_BusinessId = table.Column<string>(type: "TEXT", maxLength: 50, nullable: true),
                    Buyer_BusinessKey = table.Column<string>(type: "TEXT", maxLength: 50, nullable: true),
                    Buyer_ContactPerson = table.Column<string>(type: "TEXT", maxLength: 150, nullable: true),
                    Buyer_CustomerNumber = table.Column<string>(type: "TEXT", maxLength: 40, nullable: true),
                    Buyer_Email = table.Column<string>(type: "TEXT", maxLength: 255, nullable: true),
                    Buyer_Name = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    Buyer_Phone = table.Column<string>(type: "TEXT", maxLength: 50, nullable: true),
                    Buyer_VatId = table.Column<string>(type: "TEXT", maxLength: 20, nullable: true),
                    BuyerSource_App = table.Column<string>(type: "TEXT", maxLength: 40, nullable: true),
                    BuyerSource_Id = table.Column<string>(type: "TEXT", maxLength: 80, nullable: true),
                    BuyerSource_Title = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    BuyerSource_Url = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    Project_App = table.Column<string>(type: "TEXT", maxLength: 40, nullable: true),
                    Project_Id = table.Column<string>(type: "TEXT", maxLength: 80, nullable: true),
                    Project_Title = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    Project_Url = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    Seller_Address = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    Seller_Bic = table.Column<string>(type: "TEXT", maxLength: 11, nullable: true),
                    Seller_BusinessId = table.Column<string>(type: "TEXT", maxLength: 50, nullable: true),
                    Seller_Email = table.Column<string>(type: "TEXT", maxLength: 255, nullable: true),
                    Seller_Iban = table.Column<string>(type: "TEXT", maxLength: 34, nullable: true),
                    Seller_Name = table.Column<string>(type: "TEXT", maxLength: 150, nullable: false),
                    Seller_Phone = table.Column<string>(type: "TEXT", maxLength: 50, nullable: true),
                    Seller_Terms = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    Seller_VatId = table.Column<string>(type: "TEXT", maxLength: 20, nullable: true),
                    Seller_VatRegistered = table.Column<bool>(type: "INTEGER", nullable: false),
                    Seller_Website = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    Source_App = table.Column<string>(type: "TEXT", maxLength: 40, nullable: true),
                    Source_Id = table.Column<string>(type: "TEXT", maxLength: 80, nullable: true),
                    Source_Title = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    Source_Url = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Invoices", x => x.Id);
                    table.CheckConstraint("CK_Invoices_Credited", "\"CreditedTotal\" = 0 OR (\"CreditedTotal\" > 0 AND \"CreditedTotal\" <= \"GrossTotal\")");
                    table.CheckConstraint("CK_Invoices_Issued", "\"Status\" = 0 OR (\"Number\" IS NOT NULL AND \"IssueDate\" IS NOT NULL AND \"DueDate\" IS NOT NULL AND \"IssuedUtc\" IS NOT NULL)");
                    table.CheckConstraint("CK_Invoices_Kind", "(\"Kind\" = 0 AND \"CreditsId\" IS NULL) OR (\"Kind\" = 1 AND \"CreditsId\" IS NOT NULL AND \"GrossTotal\" <= 0)");
                    table.ForeignKey(
                        name: "FK_Invoices_Customers_CustomerId",
                        column: x => x.CustomerId,
                        principalTable: "Customers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_Invoices_Invoices_CreditsId",
                        column: x => x.CreditsId,
                        principalTable: "Invoices",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Invoices_Users_CreatedById",
                        column: x => x.CreatedById,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_Invoices_Users_IssuedById",
                        column: x => x.IssuedById,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "DraftRequests",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    UserId = table.Column<int>(type: "INTEGER", nullable: false),
                    Key = table.Column<string>(type: "TEXT", maxLength: 80, nullable: false),
                    Fingerprint = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    InvoiceId = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DraftRequests", x => x.Id);
                    table.ForeignKey(
                        name: "FK_DraftRequests_Invoices_InvoiceId",
                        column: x => x.InvoiceId,
                        principalTable: "Invoices",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_DraftRequests_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "InvoiceFiles",
                columns: table => new
                {
                    InvoiceId = table.Column<int>(type: "INTEGER", nullable: false),
                    Content = table.Column<byte[]>(type: "BLOB", nullable: false),
                    Sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InvoiceFiles", x => x.InvoiceId);
                    table.ForeignKey(
                        name: "FK_InvoiceFiles_Invoices_InvoiceId",
                        column: x => x.InvoiceId,
                        principalTable: "Invoices",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "InvoiceRows",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    InvoiceId = table.Column<int>(type: "INTEGER", nullable: false),
                    Position = table.Column<int>(type: "INTEGER", nullable: false),
                    Name = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    Description = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: true),
                    Quantity = table.Column<long>(type: "INTEGER", nullable: false),
                    Unit = table.Column<string>(type: "TEXT", maxLength: 30, nullable: true),
                    UnitPrice = table.Column<long>(type: "INTEGER", nullable: false),
                    DiscountPercent = table.Column<long>(type: "INTEGER", nullable: false),
                    VatKind = table.Column<int>(type: "INTEGER", nullable: false),
                    VatRate = table.Column<long>(type: "INTEGER", nullable: true),
                    Amount = table.Column<long>(type: "INTEGER", nullable: false),
                    SourceRowId = table.Column<string>(type: "TEXT", maxLength: 80, nullable: true),
                    CreditsRowId = table.Column<int>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InvoiceRows", x => x.Id);
                    table.ForeignKey(
                        name: "FK_InvoiceRows_Invoices_InvoiceId",
                        column: x => x.InvoiceId,
                        principalTable: "Invoices",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "InvoiceVats",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    InvoiceId = table.Column<int>(type: "INTEGER", nullable: false),
                    Kind = table.Column<int>(type: "INTEGER", nullable: false),
                    Rate = table.Column<long>(type: "INTEGER", nullable: true),
                    Net = table.Column<long>(type: "INTEGER", nullable: false),
                    Vat = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InvoiceVats", x => x.Id);
                    table.ForeignKey(
                        name: "FK_InvoiceVats_Invoices_InvoiceId",
                        column: x => x.InvoiceId,
                        principalTable: "Invoices",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "Payments",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Uid = table.Column<Guid>(type: "TEXT", nullable: false),
                    InvoiceId = table.Column<int>(type: "INTEGER", nullable: false),
                    Date = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    Amount = table.Column<long>(type: "INTEGER", nullable: false),
                    Note = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    CreatedById = table.Column<int>(type: "INTEGER", nullable: true),
                    CreatedByName = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    RemovedUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    RemovedByName = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    RemovedReason = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Payments", x => x.Id);
                    table.CheckConstraint("CK_Payments_Amount", "\"Amount\" <> 0");
                    table.ForeignKey(
                        name: "FK_Payments_Invoices_InvoiceId",
                        column: x => x.InvoiceId,
                        principalTable: "Invoices",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_Payments_Users_CreatedById",
                        column: x => x.CreatedById,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "HourClaims",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    RowId = table.Column<int>(type: "INTEGER", nullable: false),
                    App = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    EntryId = table.Column<string>(type: "TEXT", maxLength: 80, nullable: false),
                    EntryVersion = table.Column<int>(type: "INTEGER", nullable: false),
                    Date = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    Minutes = table.Column<int>(type: "INTEGER", nullable: false),
                    ReleasedUtc = table.Column<DateTime>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_HourClaims", x => x.Id);
                    table.ForeignKey(
                        name: "FK_HourClaims_InvoiceRows_RowId",
                        column: x => x.RowId,
                        principalTable: "InvoiceRows",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.InsertData(
                table: "VatRates",
                columns: new[] { "Id", "Rate", "ValidFrom", "ValidTo" },
                values: new object[,]
                {
                    { 1, 255000L, new DateOnly(2024, 9, 1), null },
                    { 2, 240000L, new DateOnly(2013, 1, 1), new DateOnly(2024, 8, 31) },
                    { 3, 135000L, new DateOnly(2026, 1, 1), null },
                    { 4, 140000L, new DateOnly(2013, 1, 1), new DateOnly(2025, 12, 31) },
                    { 5, 100000L, new DateOnly(2013, 1, 1), null }
                });

            migrationBuilder.CreateIndex(
                name: "IX_AuditEntries_ActorId",
                table: "AuditEntries",
                column: "ActorId");

            migrationBuilder.CreateIndex(
                name: "IX_AuditEntries_SubjectId_Utc",
                table: "AuditEntries",
                columns: new[] { "SubjectId", "Utc" });

            migrationBuilder.CreateIndex(
                name: "IX_AuditEntries_Utc",
                table: "AuditEntries",
                column: "Utc");

            migrationBuilder.CreateIndex(
                name: "IX_Customers_Name",
                table: "Customers",
                column: "Name");

            migrationBuilder.CreateIndex(
                name: "IX_Customers_Uid",
                table: "Customers",
                column: "Uid",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_DraftRequests_InvoiceId",
                table: "DraftRequests",
                column: "InvoiceId");

            migrationBuilder.CreateIndex(
                name: "IX_DraftRequests_UserId_Key",
                table: "DraftRequests",
                columns: new[] { "UserId", "Key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_EndedSessions_SessionId",
                table: "EndedSessions",
                column: "SessionId");

            migrationBuilder.CreateIndex(
                name: "IX_EndedSessions_Subject",
                table: "EndedSessions",
                column: "Subject");

            migrationBuilder.CreateIndex(
                name: "IX_HourClaims_Live",
                table: "HourClaims",
                columns: new[] { "App", "EntryId" },
                unique: true,
                filter: "\"ReleasedUtc\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_HourClaims_RowId",
                table: "HourClaims",
                column: "RowId");

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceRows_CreditsRowId",
                table: "InvoiceRows",
                column: "CreditsRowId");

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceRows_InvoiceId",
                table: "InvoiceRows",
                column: "InvoiceId");

            migrationBuilder.CreateIndex(
                name: "IX_Invoices_CreatedById",
                table: "Invoices",
                column: "CreatedById");

            migrationBuilder.CreateIndex(
                name: "IX_Invoices_CreditsId",
                table: "Invoices",
                column: "CreditsId");

            migrationBuilder.CreateIndex(
                name: "IX_Invoices_CustomerId",
                table: "Invoices",
                column: "CustomerId");

            migrationBuilder.CreateIndex(
                name: "IX_Invoices_IssueDate",
                table: "Invoices",
                column: "IssueDate");

            migrationBuilder.CreateIndex(
                name: "IX_Invoices_IssuedById",
                table: "Invoices",
                column: "IssuedById");

            migrationBuilder.CreateIndex(
                name: "IX_Invoices_Number",
                table: "Invoices",
                column: "Number",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Invoices_Sequence",
                table: "Invoices",
                column: "Sequence",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Invoices_Status_Settlement_DueDate",
                table: "Invoices",
                columns: new[] { "Status", "Settlement", "DueDate" });

            migrationBuilder.CreateIndex(
                name: "IX_Invoices_Uid",
                table: "Invoices",
                column: "Uid",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceVats_InvoiceId",
                table: "InvoiceVats",
                column: "InvoiceId");

            migrationBuilder.CreateIndex(
                name: "IX_Payments_CreatedById",
                table: "Payments",
                column: "CreatedById");

            migrationBuilder.CreateIndex(
                name: "IX_Payments_Date",
                table: "Payments",
                column: "Date");

            migrationBuilder.CreateIndex(
                name: "IX_Payments_InvoiceId",
                table: "Payments",
                column: "InvoiceId");

            migrationBuilder.CreateIndex(
                name: "IX_Payments_Uid",
                table: "Payments",
                column: "Uid",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Users_Email",
                table: "Users",
                column: "Email",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Users_OidcSubject",
                table: "Users",
                column: "OidcSubject",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_VatRates_Rate_ValidFrom",
                table: "VatRates",
                columns: new[] { "Rate", "ValidFrom" },
                unique: true);

            migrationBuilder.InsertData(
                table: "Settings",
                columns: new[] { "Id", "TimeZoneId", "PaymentTermDays", "NumberPrefix", "NextNumber", "Seller_Name", "Seller_VatRegistered" },
                values: new object[] { 1, "Europe/Helsinki", 14, "", 1001L, "", true });

            foreach (var sql in Constraints.SqliteCreate())
            {
                migrationBuilder.Sql(sql);
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AuditEntries");

            migrationBuilder.DropTable(
                name: "DraftRequests");

            migrationBuilder.DropTable(
                name: "EndedSessions");

            migrationBuilder.DropTable(
                name: "HourClaims");

            migrationBuilder.DropTable(
                name: "InvoiceFiles");

            migrationBuilder.DropTable(
                name: "InvoiceVats");

            migrationBuilder.DropTable(
                name: "Payments");

            migrationBuilder.DropTable(
                name: "Settings");

            migrationBuilder.DropTable(
                name: "VatRates");

            migrationBuilder.DropTable(
                name: "InvoiceRows");

            migrationBuilder.DropTable(
                name: "Invoices");

            migrationBuilder.DropTable(
                name: "Customers");

            migrationBuilder.DropTable(
                name: "Users");
        }
    }
}
