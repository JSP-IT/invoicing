# Changelog

All notable changes to this project are documented in this file. The format is based on
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and the project uses
[Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

## [0.3.0] - 2027-01-01

### Added

- **Contract Reminder** can make an invoice draft of the payments of a contract, such as its months. `GET /api/suite/source-invoices`
  tells which of them are on a draft or an issued invoice. A deleted draft or a full credit frees the payment for a new invoice.
- **Cashflow Planner** can take the payments recorded on invoices to its actual payments. `GET /api/suite/recorded-payments` tells
  them, each with an id that never changes. A payment that is removed here is no longer there.
- **Journeys of Mileage Tracker** become rows of an invoice. *Add journeys* reads a file that Mileage Tracker makes of the journeys
  for customers and projects, and the person chooses the journeys and gives the price of a kilometre. A journey can be on one invoice at a
  time, and the page tells on which one it is. A deleted draft frees it, and so does a full credit when asked. The file has nothing of the driver's own
  compensation. No setting is needed.
- The cash flow forecast is told which payment of a contract an invoice is for (`item` in `covers`), so that an invoice for January
  takes the place of January and not of the next payment.

## [0.2.0] - 2027-01-01

### Added

- **Timesheet** can ask which hours are on a draft or an issued invoice, and show what has not been invoiced yet.
- **Changed customers on drafts**: a draft whose customer came from another app is compared with the details that the app has now. The
  earlier and the current details are shown, also when the customer was merged into another, and the person takes them or keeps those
  of the draft. Issued invoices never change and are not compared.

### Fixed

- The prices in the search of Price List Builder's items have at least two decimals: 125,50 EUR, not 125,5 EUR.
- One hour entry and a payment term of one day are told in the singular: "Add 1 entry", "1 day from the date of the invoice".

## [0.1.0] - 2027-01-01

The first version.

### Added

- **Invoices**: drafts with rows, discounts, several VAT rates, reverse charge, EU supply and sales without VAT, in euros.
- **Issuing** with a running number without gaps, a date, a due date and a Finnish reference number. An issued invoice, its rows,
  the seller's and the customer's details, the totals and the PDF do not change; the database refuses it too.
- **Credit notes** for the whole invoice or a part of it, with a reference to the invoice and a reason.
- **Payments** recorded by hand. A removed payment stays visible with the reason.
- **PDF** in Finnish and English with embedded fonts, and the digits of the bank bar code as text.
- **Customers**, and **VAT rates** with the days they are in force.
- **Reports** of a period with CSV files for accounting.
- **Audit log**, example data with numbers of its own, and a personal data export.
- **Business Suite**: single sign-on, the dashboard's figures, day, agenda and notifications, invoice drafts from other apps, the
  invoices of a project and of a customer also by its records in other apps, the expected payments with what they
  replace, example data, and export and import.
- **From other apps**: customers from several apps, items of price lists, projects with their hourly rate, and approved billable hours.
  The same hours are on one live invoice, and they are checked again before issuing.
- The example data tells the same story as that of the other apps of Business Suite: the seller is Esimerkki Oy (Example Ltd), and the
  draft for the first part of the club room renovation links to its quotation, project and customer.
- **Isolated mode** without any outbound connections.
- SQLite and PostgreSQL, Finnish and English, light and dark theme.

[Unreleased]: https://github.com/JSP-IT/invoicing/compare/v0.3.0...HEAD
[0.3.0]: https://github.com/JSP-IT/invoicing/compare/v0.2.0...v0.3.0
[0.2.0]: https://github.com/JSP-IT/invoicing/compare/v0.1.0...v0.2.0
[0.1.0]: https://github.com/JSP-IT/invoicing/releases/tag/v0.1.0
