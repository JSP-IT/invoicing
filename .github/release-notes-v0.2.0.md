Invoicing 0.2.0 tells Timesheet which hours have been invoiced, and a draft tells when the customer's details have changed.

## Added

- **Timesheet** can ask which hours are on a draft or an issued invoice, and show what has not been invoiced yet.
- **Changed customers on drafts**: a draft whose customer came from another app is compared with the details that the app has now. The earlier and the current details are shown, also when the customer was merged into another, and the person takes them or keeps those of the draft. Issued invoices never change and are not compared.

## Fixed

- The prices in the search of Price List Builder's items have at least two decimals: 125,50 EUR, not 125,5 EUR.
- One hour entry and a payment term of one day are told in the singular: "Add 1 entry", "1 day from the date of the invoice".

## Upgrading

Take a backup first, as before every update. Then pull the new image and restart the container, or replace the application. No database changes and no new settings.

Business Suite 0.21.0 uses this version. Update there the whole suite as its README tells; an older suite stays with version 0.1.

## Downloads

`invoicing-v0.2.0-<platform>.zip` packages for Linux (x64, Arm64), Windows (x64) and macOS (Apple silicon) include the .NET runtime; nothing else needs to be installed. Check them against `SHA256SUMS`. The container image is `ghcr.io/jsp-it/invoicing:0.2.0` (or `:0.2`).

See the [changelog](https://github.com/JSP-IT/invoicing/blob/main/CHANGELOG.md) for details.
