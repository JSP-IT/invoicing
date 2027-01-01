# Invoicing

[![CI](https://github.com/JSP-IT/invoicing/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/JSP-IT/invoicing/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/JSP-IT/invoicing)](https://github.com/JSP-IT/invoicing/releases)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)
![.NET 10](https://img.shields.io/badge/.NET-10-512bd4)
![Blazor](https://img.shields.io/badge/Blazor-Server-512bd4)
![SQLite or PostgreSQL](https://img.shields.io/badge/SQLite%20or%20PostgreSQL-003b57)

> **Status: v0.3.0.** It is a part of
> [Business Suite](https://github.com/JSP-IT/jsp-business-suite), and it also works on its own, as described below.

In the user interface the application is called *Invoicing*, and *Laskutus* in Finnish. A self-hosted application for
invoices, credit notes and payments: write a draft, issue it with the next number, get a PDF, and follow what has been paid.
In Finnish and English, with SQLite or PostgreSQL. No paid services, external APIs or telemetry.

By JSP-IT Solutions.

![An overdue invoice with its rows, VAT, payments, customer and history](docs/screenshots/invoice.png)

**What it does not do:** it does not send invoices, by email or as e-invoices, it has no connection to a bank or an accounting
program, and it does not keep the books or make a VAT return. It is made for Finnish invoices in euros, but
[it does not promise that your invoices follow the law](docs/invoice-requirements.md).

## Contents

- [Features](#features)
- [Quick start](#quick-start)
- [Operating Modes and Deployment Options](#operating-modes-and-deployment-options)
- [Integrations with other JSP-IT applications](#integrations-with-other-jsp-it-applications)
- [How an invoice lives](#how-an-invoice-lives)
- [Roles](#roles)
- [Finnish requirements](#finnish-requirements)
- [Reports](#reports)
- [Configuration](#configuration)
- [Single sign-on](#single-sign-on)
- [Privacy](#privacy)
- [Backup and restore](#backup-and-restore)
- [Development](#development)
- [Licence](#licence)

## Features

- **Drafts** with rows, discounts, several VAT rates, reverse charge, EU supply and sales without VAT, with prices given
  with or without VAT.
- **Numbers without gaps.** An invoice gets the next number when it is issued, also when many are issued at the same moment.
- **An issued invoice does not change.** Its rows, the details of the seller and the customer, the totals and the PDF stay as
  they were. The database refuses changes too.
- **Credit notes** for the whole invoice or a part of it, never for more than is left.
- **Payments** recorded by hand, with partial payments. A payment that was wrong is removed with a reason and stays visible.
- **PDF** in Finnish or English with embedded fonts, a Finnish reference number and the digits of the bank bar code.
- **Customers** and their payment terms, and **VAT rates** with the days they are in force.
- **Reports** of invoices, VAT and payments for a period, with CSV files for accounting.
- **Audit log** of every change. The application cannot edit it.
- **Example data** that is clearly marked and never takes a real invoice number.
- **Single sign-on** with OpenID Connect, next to local accounts or instead of them.
- **Isolated mode** without any outbound connections.
- Works on phones, and follows the device's light or dark theme.

| | |
| --- | --- |
| ![The list of invoices with their status](docs/screenshots/invoices.png) | ![A draft with its customer, details, rows and totals](docs/screenshots/edit.png) |
| **Invoices** | **Writing a draft** |
| ![The PDF of an example invoice](docs/screenshots/pdf.png) | ![The amounts to credit on each row](docs/screenshots/credit.png) |
| **PDF** (an example invoice, so it cannot be paid) | **Credit note** |
| ![The same invoice in the dark theme](docs/screenshots/invoice-dark.png) | ![The seller, the numbering and the VAT rates](docs/screenshots/settings.png) |
| **Dark theme** | **Settings** (administrators) |
| <img src="docs/screenshots/invoices-phone.png" alt="The list of invoices on a phone" width="300"> | ![A draft tells which details of its customer have changed, with a button to take them](docs/screenshots/customer-changed.png) |
| **Phone** | **The customer's details have changed** in Customer Management |
| ![Journeys of a file of Mileage Tracker, chosen for an invoice with the price of a kilometre](docs/screenshots/journeys.png) | |
| **Journeys** made for the customer, from a file of Mileage Tracker | |

<details>
<summary>Kuvat suomeksi (in Finnish)</summary>

| | |
| --- | --- |
| ![Erääntynyt lasku, sen rivit, maksut ja historia](docs/screenshots/fi/invoice.png) | ![Laskut ja niiden tila](docs/screenshots/fi/invoices.png) |
| **Lasku** | **Laskut** |
| ![Luonnoksen asiakas, tiedot, rivit ja summat](docs/screenshots/fi/edit.png) | ![Esimerkkilaskun PDF](docs/screenshots/fi/pdf.png) |
| **Luonnos** | **PDF** (esimerkkilasku, jota ei voi maksaa) |
| ![Hyvitettävä summa riveittäin](docs/screenshots/fi/credit.png) | ![Myyjä, numerointi ja verokannat](docs/screenshots/fi/settings.png) |
| **Hyvityslasku** | **Asetukset** (ylläpitäjät) |
| ![Sama lasku tummalla teemalla](docs/screenshots/fi/invoice-dark.png) | <img src="docs/screenshots/fi/invoices-phone.png" alt="Laskut puhelimella" width="300"> |
| **Tumma teema** | **Puhelin** |
| ![Luonnos kertoo, mitkä asiakkaan tiedot ovat muuttuneet, ja painikkeella ne voi ottaa käyttöön](docs/screenshots/fi/customer-changed.png) | ![Ajopäiväkirjan tiedostosta laskulle valitut matkat ja kilometrin hinta](docs/screenshots/fi/journeys.png) |
| **Asiakkaan tiedot ovat muuttuneet** Asiakkuudenhallinnassa | **Asiakkaalle ajetut matkat** Ajopäiväkirjan tiedostosta |

</details>

## Quick start

With Docker:

```bash
git clone https://github.com/JSP-IT/invoicing.git
cd invoicing
docker compose up -d
```

Open http://localhost:8080 on the same computer. The first visit asks you to create the administrator's account, so do that right away.
Then, under **Manage**:

1. **Settings:** fill in the seller. An invoice cannot be issued without the name, the address, the business ID and the IBAN.
   Check whether the VAT register is ticked, choose the first number, and **check the VAT rates**. The first number cannot be
   changed after the first invoice.
2. **Users:** add the people, and give those who make invoices the role *Editor*.

With PostgreSQL instead of SQLite:

```bash
POSTGRES_PASSWORD=change-me docker compose -f compose.yaml -f compose.postgres.yaml up -d
```

### Ready-made image and packages

Each [release](https://github.com/JSP-IT/invoicing/releases) has an
image `ghcr.io/jsp-it/invoicing:<version>` for `linux/amd64` and `linux/arm64`, and packages for Linux, Windows and macOS that
include the .NET runtime.

### Sample data

In the same folder, this adds a fictitious company with its invoices to an empty database:

```bash
SAMPLE_DATA=true DEFAULT_LANGUAGE=en docker compose up -d
```

The company is in the default language: `fi` or `en`. Sign in as `admin@example.com`, `editor@example.com` or
`viewer@example.com` with the password `sample-password`. The password is public, so never use the sample data for real work.

## Operating Modes and Deployment Options

Invoicing works on its own, without Business Suite or any other service: one server with its own accounts, and a browser for
everyone. That is the default.

| Mode | Support | In this app |
| --- | --- | --- |
| Standalone | Supported | The default: accounts and passwords of its own, SQLite in the same container or folder. |
| Server | Supported | Always a server, with Docker or the .NET runtime. PostgreSQL is optional. |
| Local | Not applicable | The numbers come from one series, so the invoices are on a server and never only in one browser. |
| Offline | Not supported | The pages need a connection to the application's server all the time, so that a number is never given twice. The internet is not needed. |
| Isolated | Supported | `ISOLATED_MODE=true` stops every outbound connection. See [Isolated mode](#isolated-mode). |
| Headless | Not supported | Everything is done in the browser. |
| Suite-integrated | Supported on this side, not yet tried in a real suite | Single sign-on, the dashboard's figures, day and notifications, drafts from other apps, and customers, items, projects and hours from them. |

| | |
| --- | --- |
| Needs a server | Yes, one of your own. A computer in the office network is enough. |
| Internet | Not needed in use, when the single sign-on provider is inside the organisation or not used |
| Local network | From the browsers to the server; with PostgreSQL, from the server to the database |
| Sign-in | Own accounts with passwords; [single sign-on](#single-sign-on) next to them or instead of them |
| Where the data is | In the server's SQLite file, or in PostgreSQL. The PDF files are in the database. |
| Data this app owns | Invoices, credit notes, payments, VAT rates, and its own list of customers |
| Synchronization | None. What is taken from another app is copied, and later changes in either app stay there. |
| Backup and restore | See [Backup and restore](#backup-and-restore) |

### Isolated mode

`ISOLATED_MODE=true` stops every outbound connection of the application, whatever the other settings say. People sign in
with local accounts, the suite features are off, and administrators see a badge and a notice. The settings that are
ignored are listed by name in the log at start. The database connection is not affected.

If no administrator has a password, because everyone has used single sign-on, the first-run setup page opens again. It
gives the person with that email address a password and the administrator's role. It asks for a code that is in the server's log
and changes at every start:

```bash
docker compose logs app | grep "setup page"
```

### When something is not available

- **The application's server**: the pages stop working until it answers. What was not saved is lost.
- **The internet**: no effect on the application itself.
- **The single sign-on provider**: signing in through it is not possible. People who are signed in go on, and passwords
  work if they are on.
- **The suite's dashboard**: the bell and the administrators' messages are not shown. Everything else works.
- **An app whose customers, items or projects are searched**: the search says that it does not answer, and you can type the
  details. When customers are searched in several apps, the others are still shown.
- **Timesheet**: an invoice that has hours is not issued until they have been checked there again. If it does not answer, you can
  confirm that you have checked them yourself, and the audit log has that.
- **In isolated mode**: no single sign-on, no searches and no suite features. Links that were made earlier are kept.

### Examples

- **A small company on one computer**: `docker compose up -d` as in [Quick start](#quick-start). It listens only on that
  computer until you put a reverse proxy with HTTPS in front of it.
- **With other apps**: the settings of [single sign-on](#single-sign-on) and [Business Suite](#business-suite).
- **In a closed network**: load the image from a file, tag it `invoicing:local`, and start with
  `ISOLATED_MODE=true docker compose up -d --no-build`.

How the modes work in the whole suite:
[operating modes](https://github.com/JSP-IT/jsp-business-suite/blob/main/docs/operating-modes.md).

## Integrations with other JSP-IT applications

Every integration is optional and off until its setting is given. They follow the suite's
[integration contract](https://github.com/JSP-IT/jsp-business-suite/blob/main/docs/integration.md) and need the versions of the
other apps that are in Business Suite 0.20.0 or later.

| Application | Integration | Data exchanged | Requirements |
| --- | --- | --- | --- |
| Business Suite | Dashboard, from this app | Overdue and unpaid invoices and drafts, due dates and notifications | Single sign-on |
| Business Suite | Example data, export and import, both ways | The organisation's records as one file, for administrators | The same |
| Business Suite | Bell and messages, to this app | What the dashboard shows in every app | `SUITE_URL` |
| Quotation Calculator | Invoice draft of an accepted quotation, to this app | The chosen rows, the customer, the project and a link | Its setting `SUITE_INVOICE_DRAFT_URL`, the role *Editor* here |
| Contract Reminder | Invoice draft of the payments of a contract, to this app | One row for each chosen payment, the customer and a link | Its setting `SUITE_INVOICE_DRAFT_URL`, the role *Editor* here |
| Contract Reminder | Which payments of a contract are on an invoice, from this app | The invoice's number, title, status and a link. No amounts | A role here |
| Customer Management, Quotation Calculator, Contract Reminder | Customers, to this app | Name, business ID, contact and billing details, payment term and a link | `SUITE_DIRECTORY_URL`, a role in the app |
| Price List Builder | Items, to this app | Name, unit, price and VAT rate | `SUITE_CATALOG_URL`, a role in Price List Builder |
| Timesheet | Approved billable hours, to this app | Day, length, description, the person's name, project and customer. No prices | `SUITE_BILLABLE_TIME_URL`, the role of supervisor or administrator in Timesheet |
| Mileage Tracker | Journeys made for customers and projects, to this app, in a file that a person moves | Day, route, purpose, distance, customer and project. No prices, and nothing of the vehicle or the driver's compensation | A Mileage Tracker with *Journeys for invoices*. No setting |
| Timesheet | Hours that are on an invoice, from this app | Which entries are on a draft or an issued invoice, and the invoice's number, customer and link. No amounts, and no names of people | A Timesheet that asks for it: its setting `SUITE_INVOICED_TIME_URL`, a role here |
| Project Management | Projects, to this app | Name, code, customer, hourly rate and a link | `SUITE_PROJECTS_URL`, a role in Project Management |
| Project Management | Invoices of a project, from this app | Only sums | Its setting `SUITE_PROJECT_INVOICES_URL`, a role here |
| Customer Management | Invoices of a customer, from this app | Number, title, status, date and a link | A role here |
| Cashflow Planner | Expected payments, from this app | Open amounts by due date, and what they replace in other apps | A Cashflow Planner that knows `covers`; otherwise a quotation and its invoice are counted twice |
| Cashflow Planner | Recorded payments, from this app | Day, amount, the invoice's number and title, the customer and a link. No notes | Its setting `SUITE_RECORDED_PAYMENTS_URL`, a role here |

**Example of the hours**: an editor writes a draft, chooses *Add hours*, picks the approved hours of the project for January and
gives the price of an hour. The hours become rows. Before the invoice is issued, Timesheet is asked whether they are still approved
and unchanged. The same hours cannot be on two invoices.

**Example of the journeys**: a technician records the journeys in Mileage Tracker with their customers and projects. At the end of
the month the technician chooses *Journeys for invoices* there and gives the file to the one who invoices. The editor chooses *Add journeys* in a draft
and picks the file. The journeys of the invoice's project or customer are shown first, each with the invoice that it is on already. The editor chooses
journeys and gives the price of a kilometre without VAT, which is what the customer pays. The same file works for every customer of the month. The journeys
are not checked again before the invoice is issued, because Mileage Tracker has no server to ask. The format is in
[the suite's contract](https://github.com/JSP-IT/jsp-business-suite/blob/main/docs/integration.md#journeys-for-invoices).

**When a customer has changed**: a draft keeps its own copy of the customer. When an editor opens a draft whose customer came from
another app, the details are compared with that app. If they are no longer the same, or the customer has been merged into another, the
draft shows the earlier and the current details, and the person takes the current ones into the form or keeps those of the draft.
A detail that the other app does not have is not a difference, and the draft keeps its own. Nothing changes before the draft is
saved, and a comparison that fails stops nothing. An issued invoice never changes and is not compared. The payment term is the
invoice's own and is not compared. The customer on the page *Customers* does not change either: update it there with *Get the current
details*, and the next invoices start from them.

**Example of the quotation**: a person makes an invoice draft of the first rows of an accepted quotation in Quotation Calculator,
and finishes it here. If they later choose a row that is on an invoice already, they are told so and decide what to do.

**Example of a contract**: a maintenance contract of 400 euros a month is in Contract Reminder. At the end of February a person
chooses February there, and a draft with that month is here to be checked and issued. Contract Reminder shows the invoice beside
February, and the forecast of Cashflow Planner takes the invoice in the place of that month. If the draft is deleted or the invoice is
credited in full, February can be chosen again.

### Business Suite

With [single sign-on](#single-sign-on), the application can be a part of
[Business Suite](https://github.com/JSP-IT/jsp-business-suite). [docs/api.md](docs/api.md) describes the endpoints.

| Variable | Meaning |
| --- | --- |
| `SUITE_URL` | The dashboard's address. Adds a link to it, the bell and the administrators' messages. |
| `SUITE_INTERNAL_URL` | The dashboard's address for calls from the server, when it is another one. |
| `SUITE_DIRECTORY_URL` | The addresses of the apps whose customers can be searched, for calls from the server, separated by commas. The results are shown by app in this order. |
| `SUITE_CATALOG_URL` | The address of Price List Builder for calls from the server. |
| `SUITE_BILLABLE_TIME_URL` | The address of Timesheet for calls from the server. |
| `SUITE_PROJECTS_URL` | The address of Project Management for calls from the server. |

- **Sign-in and roles**: every call has the person's own access token, so the other app shows only what the person may
  see. The token must have the other app in its audience: at Keycloak that is an audience mapper of the client.
- **One language**: the application is in the language the person has chosen in the suite, and FI/EN in the top bar changes it in
  the suite too.
- **Who owns the data**: this app owns the invoices, and tells the others only what they ask. A customer, an item, a project or an
  hour belongs to the app it came from; here is a copy and a link. This app never writes to another app.
- **Billing the same hours and journeys once** is the job of this app. Each row keeps the ids and versions of its hours or journeys. A
  deleted draft frees them, and a credit note frees those of a row that is credited in full only when you ask for it.
- **When the other side is away or isolated**: see [When something is not available](#when-something-is-not-available).

How the apps of the suite work together:
[app connections](https://github.com/JSP-IT/jsp-business-suite/blob/main/docs/app-connections.md).

## How an invoice lives

| Status | What can be done |
| --- | --- |
| **Draft** | Everything can be changed, and the draft can be deleted. It has no number, and its PDF says that it is a draft. |
| **Issued** | It has a number, a date, a due date, a reference number and a PDF, and cannot be changed or deleted. Payments are recorded, and it can be credited. |
| **Partly paid**, **Paid** | By the payments that have been recorded. |
| **Credited** | A credit note has taken the whole invoice back. |
| **Overdue** | The due date has passed and something is open. It follows from the date. |

- **Corrections** are made with a credit note. It is issued at once with the next number of the same series, and refers to the
  invoice. Then write a new invoice if one is needed.
- **Numbers**: the date of the invoice is always the day of issuing. A text before the number, such as `2027-`, can be changed at any
  time, but the running number goes on.
- How amounts, VAT, credits and statuses are counted: [calculation rules](docs/calculations.md).

## Roles

| Role | Can |
| --- | --- |
| **Viewer** | See and download every invoice, the customers and the reports. |
| **Editor** | Also write, issue and credit invoices, record and remove payments, and manage customers. |
| **Administrator** | Also manage users, the seller, the numbering, the VAT rates and the example data, and read the audit log. |

Everybody with a role sees every invoice. Permissions are checked on the server from the current account for every action, so a
role that was taken away stops working at once, also in a page that is already open.

## Finnish requirements

[docs/invoice-requirements.md](docs/invoice-requirements.md) has a table of what the Finnish VAT Act and the Tax Administration ask of
an invoice, with the sources, and how the app covers each point or does not. It is not legal advice. The page ends with a list of
what you must check yourself.

## Reports

The page **Reports** has the invoices, the credit notes, the VAT by rate and the payments of a period. The two CSV files are for
accounting: [docs/accounting-csv.md](docs/accounting-csv.md) describes the columns. The VAT is by the dates of the invoices, so it is
**not a VAT return**: the sale can belong to another period.

## Configuration

`compose.yaml` reads these from the environment or an `.env` file:

| Variable | Default | Meaning |
| --- | --- | --- |
| `HTTP_PORT` | `8080` | The port on the host. |
| `HTTP_ADDRESS` | `127.0.0.1` | The address on the host. `0.0.0.0` opens the application to the network without encryption; prefer a reverse proxy. |
| `DEFAULT_LANGUAGE` | `fi` | `fi` or `en`, before a person has chosen. |
| `SECURE_COOKIES` | `false` | Set to `true` when the application is served over HTTPS. |
| `TRUSTED_PROXIES` | empty | IP addresses of reverse proxies whose forwarded headers are trusted, separated by commas. |
| `TRUSTED_NETWORKS` | empty | The same as networks, such as `172.16.0.0/12`, when the proxy's address changes. |
| `SAMPLE_DATA` | `false` | Adds the sample data to an empty database, in the default language. |
| `POSTGRES_PASSWORD` | – | Required with `compose.postgres.yaml`. |

Without Docker, the settings are those of [appsettings.json](src/Invoicing/appsettings.json); as environment
variables, `Security:SessionMinutes` is written `Security__SessionMinutes`.

Serve the application over HTTPS through a reverse proxy when it is used over a network.

The person's own time zone is used for the times shown. The dates of invoices and overdue days follow the organisation's time zone
in the settings.

## Single sign-on

The application signs people in through an OpenID Connect provider, such as Keycloak, with the authorization code flow
and PKCE. Local accounts keep working next to it unless they are turned off.

| Variable | Meaning |
| --- | --- |
| `OIDC_ISSUER` | The issuer, such as `https://auth.example.com/realms/example`. Turns single sign-on on. |
| `OIDC_CLIENT_ID` | The client id, by default `invoicing`. |
| `OIDC_CLIENT_SECRET` | The client secret, or `OIDC_CLIENT_SECRET_FILE` with the path of a file that has it. |
| `OIDC_PROVIDER_NAME` | The name on the sign-in button. |
| `PUBLIC_URL` | The application's own address, such as `https://invoices.example.com`. Required. |
| `AUTH_LOCAL_LOGIN` | `false` turns off passwords and the first-run setup, and the sign-in page goes straight to the provider. |

At the provider, make a confidential client with the redirect address `<PUBLIC_URL>/auth/oidc/callback` and the
sign-out address `<PUBLIC_URL>/`. Give it the client roles `viewer`, `editor` and `admin`, and see that the tokens
have them in `resource_access.invoicing.roles`.

- A person without any of the roles does not get in. With several, the most privileged one counts.
- The role is updated at every sign-in, and the audit log records a change.
- An existing account is linked by its email address, only if the provider has verified the address.
- Signing out elsewhere ends the application's session too: OpenID Connect Back-Channel Logout. Set the client's
  back-channel logout URL at the provider to `/auth/oidc/backchannel-logout` at an address of the application that the
  provider reaches, for example `http://invoicing:8080/auth/oidc/backchannel-logout`, and have the session id (`sid`) sent
  with it. When the person signs out, or an administrator ends their session at the provider, the application refuses the
  cookies of that session at once, and a page that is open ends within a minute. Other browsers and password sessions go
  on. The application remembers an ended session for at least 30 days and at least as long as its cookies live. If it does not answer
  when the provider calls, its session lasts until it expires. Without single sign-on the address answers 404.

## Privacy

The application stores the names and email addresses of its users, the details of customers and their contact persons, the invoices
with their PDF files, and the audit log. It does not store IP addresses, and passwords are stored only as hashes.

- A person downloads their own data under **My account**; an administrator can export it for them under **Users**, which
  the audit log records.
- Closing an account ends its sessions and keeps the records.
- A sign-in through single sign-on stores the provider's identifier of the person. After a sign-out at the provider the
  application keeps the identifier of the ended session, or of the person, for at least 30 days. The provider's tokens stay in the
  server's memory until the person signs out.
- **Nothing is deleted automatically.** Issued invoices cannot be deleted at all, because they must be kept for years. Do not write
  more about people on an invoice than it needs.

## Backup and restore

With SQLite, the volume `data` holds the database, with the PDF files in it, and the keys that protect the sign-in cookies:

```bash
docker compose stop
docker compose cp app:/data ./backup
docker compose start
```

To restore, copy the files back to the stopped container with `docker compose cp ./backup/. app:/data`. With
PostgreSQL, back the database up with `pg_dump`. Restoring an old backup loses the invoices that were issued after it, and their
numbers would be given again: compare the last number with the invoices you have sent before you issue anything.

## Development

See [CONTRIBUTING.md](CONTRIBUTING.md). The application is ASP.NET Core and Blazor on .NET 10:

- `src/Invoicing.Core`: amounts, VAT, credits and reference numbers, without other dependencies
- `src/Invoicing/Work`: the rules and permissions
- `src/Invoicing/Suite`: single sign-on, isolated mode, the suite endpoints and the readers of other apps
- `src/Invoicing/Data`: the database, its migrations and the constraints that also hold outside the application
- `src/Invoicing/Reports`: the PDF and the CSV files
- `src/Invoicing/Components`: the pages

Report security problems as described in [SECURITY.md](SECURITY.md).

## Licence

[MIT](LICENSE). The licences of the dependencies are in [docs/dependency-licenses.md](docs/dependency-licenses.md).
