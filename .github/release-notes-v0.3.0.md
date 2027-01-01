Invoicing 0.3.0 makes invoices of a contract's payments and of journeys, and tells Cashflow Planner which payments have come.

## Added

- **Contract Reminder** can make an invoice draft of the payments of a contract, such as its months. `GET /api/suite/source-invoices` tells which of them are on a draft or an issued invoice. A deleted draft or a full credit frees the payment for a new invoice.
- **Cashflow Planner** can take the payments recorded on invoices to its actual payments. `GET /api/suite/recorded-payments` tells them, each with an id that never changes. A payment that is removed here is no longer there.
- **Journeys of Mileage Tracker** become rows of an invoice. *Add journeys* reads a file that Mileage Tracker makes of the journeys for customers and projects, and the person chooses the journeys and gives the price of a kilometre. A journey can be on one invoice at a time, and the page tells on which one it is. A deleted draft frees it, and so does a full credit when asked. The file has nothing of the driver's own compensation. No setting is needed.
- The cash flow forecast is told which payment of a contract an invoice is for (`item` in `covers`), so that an invoice for January takes the place of January and not of the next payment.

## Upgrading

Take a backup first, as before every update. Then pull the new image and restart the container, or replace the application. No database changes and no new settings.

Business Suite 0.22.0 uses this version. Update there the whole suite as its README tells; an older suite stays with version 0.2.

## Downloads

`invoicing-v0.3.0-<platform>.zip` packages for Linux (x64, Arm64), Windows (x64) and macOS (Apple silicon) include the .NET runtime; nothing else needs to be installed. Check them against `SHA256SUMS`. The container image is `ghcr.io/jsp-it/invoicing:0.3.0` (or `:0.3`).

See the [changelog](https://github.com/JSP-IT/invoicing/blob/main/CHANGELOG.md) for details.
