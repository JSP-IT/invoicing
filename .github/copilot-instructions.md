# Instructions for developers and AI agents

Invoicing makes invoices, credit notes and their PDF files, and follows payments: ASP.NET Core and Blazor Server on .NET 10, with SQLite or
PostgreSQL. It is one of the Business Suite apps.

## Build and test

```bash
dotnet run --project src/Invoicing     # http://localhost:5080, with the sample data
dotnet build                           # warnings are errors
dotnet format --verify-no-changes
dotnet test --solution Invoicing.slnx
dotnet run scripts/check-licenses.cs
```

The tests run on PostgreSQL too: see [CONTRIBUTING.md](../CONTRIBUTING.md).

## Lasting rules

- **Works alone**: every feature works with the app's own accounts, without the suite or any other service.
- **Operating modes**: standalone, server, isolated and suite-integrated. Do not add an offline or browser-only mode, a
  PWA, a command-line tool or a synchronization without a decision by the maintainers.
- **One gate for outbound connections**: every request goes through `IHttpClientFactory`, whose clients all have
  `Suite/OutboundGate.cs` (set in `Program.cs`). Never make an `HttpClient` by hand. The handlers of single sign-on have
  clients of their own, so they are not registered at all when `ISOLATED_MODE=true`. `IsolatedModeTests` checks this.
- **Data**: the app owns invoices, credit notes, payments, VAT rates and its own customers. It has no shared database and never
  writes to another app. A customer, an item, a project or hours from another app are copied with a link to the record; there is no
  two-way synchronization. If the app ever sends records to another app, it must go one way, with stable ids and an idempotency key.
- **Integrations are optional**, off without their setting, and never advertised before they exist. When the other app is
  away, the page says so and the work goes on.
- **Rules and permissions** belong in `src/Invoicing/Work`, checked on the server for every action, never only in a page.
- **An issued invoice never changes**, and neither do its number, PDF and payments. The database refuses it too (`Data/Constraints.cs`).
  Corrections are credit notes. Never add an endpoint, a page or a setting that edits, renumbers or deletes issued invoices.
- **Numbers have no gaps.** A number is given only in the transaction that issues the invoice.
- **Example data never touches real data**: no number of the real series, not in reports, exports, sums or covers.
- **Amounts** are `decimal`, and every rounding is in `src/Invoicing.Core`, as [docs/calculations.md](../docs/calculations.md) tells.
- **No claims of legal compliance.** [docs/invoice-requirements.md](../docs/invoice-requirements.md) has the sources and the gaps.
- **PDFsharp stays at 6.2.4**: later versions are AGPL.
- **No** telemetry, external services, CDNs or web fonts. The Content Security Policy blocks inline styles and scripts.
- **Personal data**: do not log names, descriptions or email addresses.
- **Texts** in Finnish and English, always both: `Localization/en.json` and `Localization/fi.json`.
- **Accessibility**: labels, keyboard use, never colour alone. Check the light and dark themes and a phone's width.
- **Time**: store UTC and test both daylight-saving changes.

## In the same change

- Tests, migrations for both databases when the model changes, and a line under *Unreleased* in
  [CHANGELOG.md](../CHANGELOG.md).
- When a mode, a setting or an integration changes: the README sections *Operating Modes and Deployment Options* and
  *Integrations with other JSP-IT applications* with their tables, [docs/api.md](../docs/api.md), and the suite's registry
  (`internal/modules` in [jsp-business-suite](https://github.com/JSP-IT/jsp-business-suite)).
- Commit messages are plain English sentences, with no `Co-authored-by` or AI attribution lines.

## Rules of the whole suite

- [New app checklist](https://github.com/JSP-IT/jsp-business-suite/blob/main/docs/new-app-checklist.md)
- [Operating modes](https://github.com/JSP-IT/jsp-business-suite/blob/main/docs/operating-modes.md)
- [Data ownership](https://github.com/JSP-IT/jsp-business-suite/blob/main/docs/data-ownership.md)
- [Integration contract](https://github.com/JSP-IT/jsp-business-suite/blob/main/docs/integration.md)
