First release of Invoicing (Finnish: Laskutus), a self-hosted application for invoices, credit notes and payments. Write a draft, issue it with the next number, get a PDF, and follow what has been paid. In Finnish and English.

## Highlights

- **Invoices** with several VAT rates, discounts, reverse charge, EU supply and sales without VAT.
- **Numbers without gaps**, also when several people issue at the same moment, and a Finnish reference number.
- **An issued invoice does not change**: corrections are made with a credit note for the whole invoice or a part of it.
- **Payments**, overdue invoices, **reports** of a period and CSV files for accounting.
- **PDF** in Finnish and English with embedded fonts.
- **Self-hosted**: a Docker image and Compose files, SQLite by default, PostgreSQL supported. No external services or telemetry, and an **isolated mode** without any outbound connections.
- **Integrations**: optional single sign-on (OpenID Connect), the Business Suite endpoints, and customers, price list items, projects and approved hours from the other apps of the suite.

## Good to know

- It does not send invoices, by email or as e-invoices, and has no connection to a bank or an accounting program.
- Invoices are in euros. The bar code is only digits, not a picture.
- The [list of Finnish requirements](https://github.com/JSP-IT/invoicing/blob/v0.1.0/docs/invoice-requirements.md) is not legal advice. Check your invoices yourself.
- Single sign-on and the connections to other apps are tested with simulated ones, not yet with a Keycloak server or the apps themselves.

## Getting started

```bash
git clone --branch v0.1.0 https://github.com/JSP-IT/invoicing.git
cd invoicing
docker compose up -d
```

Open http://localhost:8080 on the same computer and create the administrator's account. See the [README](https://github.com/JSP-IT/invoicing/blob/v0.1.0/README.md) for sample data, configuration, PostgreSQL, single sign-on and backups.

## Downloads

`invoicing-v0.1.0-<platform>.zip` packages for Linux (x64, Arm64), Windows (x64) and macOS (Apple silicon) include the .NET runtime; nothing else needs to be installed. Check them against `SHA256SUMS`. The container image is `ghcr.io/jsp-it/invoicing:0.1.0` (or `:0.1`).

See the [changelog](https://github.com/JSP-IT/invoicing/blob/main/CHANGELOG.md) for details.
