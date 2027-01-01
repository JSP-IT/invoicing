# Suite endpoints

Invoicing offers the endpoints of the Business Suite integration contract, version 1, under `/api/suite/`.
They exist only when [single sign-on](../README.md#single-sign-on) is on and answer 404 otherwise, also in
[isolated mode](../README.md#isolated-mode).

## Requests

- **Authentication:** `Authorization: Bearer <access token>`, an access token of the single sign-on provider. The
  issuer, the signature, the lifetime and the audience (the app's client id) are checked. The role comes from the
  token, and a person without an account gets one, as at the first sign-in.
- **Language:** `Accept-Language` with `fi` or `en`.
- **Caching:** every answer has `Cache-Control: no-store`.

| Endpoint | Role | Purpose |
| --- | --- | --- |
| `GET /api/suite/summary` | any | Numbers for the dashboard |
| `GET /api/suite/feed` | any | Due dates of a day, and what others did on it |
| `GET /api/suite/agenda` | any | Due dates of unpaid invoices over a period |
| `GET /api/suite/notifications` | any | The person's own invoices that became overdue or were paid |
| `POST /api/suite/invoice-drafts` | editor, admin | Makes a draft of the rows of another app, such as an accepted quotation |
| `GET /api/suite/project-invoices` | any | Sums of the invoices of projects, for Project Management |
| `GET /api/suite/customer-records` | any | The invoices of a customer, for Customer Management |
| `GET /api/suite/cashflow` | any | Expected payments, for Cashflow Planner |
| `GET /api/suite/recorded-payments` | any | The payments recorded on invoices, for Cashflow Planner |
| `GET /api/suite/invoiced-time` | any | The time entries that are on an invoice, for Timesheet |
| `GET /api/suite/source-invoices` | any | The rows of a record of another app that are on an invoice, for Contract Reminder |
| `GET /api/suite/demo` | any | Whether there is example data, and the address of the invoice of the club room renovation |
| `POST /api/suite/demo`, `DELETE /api/suite/demo` | admin | Adds or removes example data |
| `PUT /api/suite/demo/links` | admin | Links the example data to that of the other apps |
| `GET /api/suite/export` | admin | Everything the organisation has in the app |
| `GET /api/suite/import`, `POST /api/suite/import` | admin | Whether an import is possible; the import |

No endpoint issues, changes or sends an invoice.

The provider of single sign-on also calls `POST /auth/oidc/backchannel-logout` with a signed `logout_token` in a form
(OpenID Connect Back-Channel Logout 1.0), when a person signs out there. It answers an empty `200`, also when the app has
no such session; `400` with `{"error": "invalid_request"}`; `503` with `{"error": "unavailable"}` when the provider's
keys cannot be fetched; and `404` without single sign-on.

## Errors

An error is a problem document (`application/problem+json`) with a stable `error` and a translated `message`:

| Status | `error` | When |
| --- | --- | --- |
| 400 | `validation`, `invalid_range` | A parameter is not valid. |
| 401 | `unauthorized`, `invalid_token` | The token is missing or not valid. |
| 403 | `forbidden` | No role in this app, a closed account, or the endpoint needs a higher role. |
| 413 | `too_large` | The request is larger than the endpoint takes. |
| 503 | `unavailable` | The keys of the single sign-on provider cannot be read. |

A refused [draft](#invoice-drafts) and a refused [import](#export-and-import) answer plain JSON.

## Amounts

Amounts are strings with a dot and two decimals, such as `"1240.00"`. The currency is always `EUR`.

## Summary

```json
{
  "contract": 1,
  "app": "invoicing",
  "items": [
    { "id": "overdue", "label": "Overdue invoices", "value": 1, "tone": "danger", "url": "https://invoices.example.com/?filter=overdue" },
    { "id": "unpaid", "label": "Unpaid invoices", "value": 4, "tone": "neutral", "url": "https://invoices.example.com/?filter=unpaid" },
    { "id": "drafts", "label": "Drafts", "value": 2, "tone": "neutral", "url": "https://invoices.example.com/?filter=drafts" }
  ]
}
```

The numbers are those of the lists that the links open. An overdue invoice is also unpaid.

## Feed, agenda and notifications

`GET /api/suite/feed?date=2027-02-10&tz=Europe/Helsinki`. Both parameters are optional: today, and the person's own time
zone. `GET /api/suite/agenda?from=2027-02-01&to=2027-02-28&tz=Europe/Helsinki` needs a period of at most 92 days.

| Item | `kind` | `id` | Day and `tone` |
| --- | --- | --- | --- |
| An unpaid invoice | `agenda` | `due:12` | Its due date, all day. `danger` when it is overdue, `warning` on the day, otherwise `neutral`. |
| An invoice that somebody else issued or credited, a draft that came from another app, a payment that somebody else recorded | `activity` | `step:31` | When it happened. A payment is `good`. |

- **`scope=all`** in the agenda gives everybody's invoices. Without it the agenda has those that the person made or issued,
  for a personal calendar. The feed always has everybody's.
- **`mine`** is `true` for invoices that the person made or issued.
- The feed has at most 50 items, and the agenda 500, the nearest to today.

`GET /api/suite/notifications?since=2027-01-11T00:00:00Z`. `since` is an RFC 3339 time; without it, the last 30 days. At
most 100 items, the newest first, and only of invoices that the person made or issued:

| Kind | `id` | `time` |
| --- | --- | --- |
| `invoice_overdue` | `overdue:12` | The beginning of the day after the due date |
| `invoice_paid` | `paid:12` | When somebody else recorded the last payment |

A notification disappears when it no longer applies.

## Invoice drafts

`POST /api/suite/invoice-drafts` with an optional `Idempotency-Key` (1 to 80 letters, digits, `_`, `.`, `:` or `-`):

```json
{
  "source": { "app": "quotation-calculator", "id": "quote:42", "title": "Q-2026-0042 Club room renovation", "url": "https://quotes.example.com/quotes/42" },
  "customer": { "app": "customer-management", "id": "customer:12", "name": "Asunto Oy Koivurinne", "businessId": "1234567-8", "address": "Koivukuja 3\n00100 Helsinki" },
  "project": { "app": "project-management", "id": "project:5", "title": "Club room renovation" },
  "title": "Club room renovation",
  "reference": "Q-2026-0042",
  "currency": "EUR",
  "pricesIncludeVat": false,
  "repeat": false,
  "rows": [
    { "id": "row:7", "name": "Painting", "description": "Two coats", "unit": "h", "quantity": "24", "unitPrice": "62.00", "discountPercent": "0", "vatRate": "25.5" }
  ]
}
```

| Field | Rules |
| --- | --- |
| `source` | Required, with all four fields. |
| `customer` | Required, with `name`. `app` and `id` when the customer is a record of another app. `contactPerson`, `email`, `phone`, `address` and `billingAddress` are optional. |
| `project` | Optional, with `app` and `id`. |
| `title`, `reference` | Optional, at most 200 and 100 characters. Without a title the source's is used. |
| `currency` | Required, and only `EUR`. |
| `rows` | 1 to 200. `id`, `name`, `quantity` and `unitPrice` are required. Every `id` is there once and always means the same row of the source, also a row for a discount. |
| Numbers | Strings with a dot and at most four decimals. A discount can be a row with a negative `unitPrice`. |
| `vatRate` | `null` or missing leaves the rate to be chosen before issuing. `"0"` makes a row without VAT, whose reason the person writes before issuing. |

The body is at most 4 MB. A new draft answers `201`, and the same key with the same request the same draft again with `200`
and `Idempotent-Replayed: true`:

```json
{ "contract": 1, "app": "invoicing", "draft": { "id": "invoice:7", "title": "Club room renovation", "status": "draft", "url": "https://invoices.example.com/invoices/7" } }
```

| Status | `error` | When |
| --- | --- | --- |
| 400 | `invalid_json` | The body is not a JSON object. |
| 400 | `validation` | `issues` has the `path` and the `message` of everything that is wrong. |
| 409 | `already_invoiced` | Rows of the same source are on a draft or an issued invoice and have not been credited in full. `rows` has their ids and `existing` at most 20 of the invoices (`id`, `title`, `status`, `url`). With `"repeat": true`, which the other app sends only after the person has confirmed it, the draft is made. |
| 422 | `idempotency_key_reused` | The same key with another request. |

The customer is found in the register by the record of the other app, then by the business ID, and otherwise added. **A
customer who is already in the register is never changed.** The draft has the address and the contact details of the request,
and the customer number, the VAT ID and the payment term of the register.

## Invoices of a project

`GET /api/suite/project-invoices?ids=project:5,project:6`, with 1 to 50 ids of Project Management:

```json
{
  "contract": 1,
  "app": "invoicing",
  "name": "Invoicing",
  "currency": "EUR",
  "items": [
    { "project": "project:5", "count": 2, "invoiced": "3720.00", "outstanding": "1240.00", "drafts": 1 }
  ]
}
```

- `count` is the number of issued invoices without credit notes, `invoiced` their total **without VAT** less the credits, and
  `outstanding` what has not been paid, **with VAT**. `drafts` is the number of drafts.
- A project without invoices is there with zeros. Example data is not counted.

## Invoices of a customer

`GET /api/suite/customer-records?customer=customer:12&businessId=1234567-8&refs=quotation-calculator/customer:3&limit=20`.
`customer` is an id of Customer Management. `businessId` is optional and finds invoices that have the same business ID but no
link. `refs` is optional: the other records that Customer Management knows to be the same customer, as `<app>/<id>` separated by
commas, at most 50. It finds the invoices of this app's customer of that id (`invoicing/customer:5`), and those whose customer
came from that record of another app. A name alone is never enough. `limit` is 1 to 50, by default 20.

```json
{
  "contract": 1,
  "app": "invoicing",
  "name": "Invoicing",
  "total": 3,
  "items": [
    { "id": "invoice:12", "kind": "invoice", "title": "1042 Club room renovation", "status": "overdue", "statusText": "Overdue", "date": "2027-01-11", "url": "https://invoices.example.com/invoices/12" }
  ]
}
```

`status` is `draft`, `issued`, `partially_paid`, `paid`, `credited`, `overdue` or `credit_note`. Drafts come first, then the
newest. `total` counts all, also those over the limit.

## Expected payments

`GET /api/suite/cashflow?from=2027-02-01&to=2027-04-30`, at most 731 days:

```json
{
  "contract": 1,
  "app": "invoicing",
  "name": "Invoicing",
  "currency": "EUR",
  "items": [
    {
      "id": "invoice:12", "source": "invoice:12", "direction": "in", "date": "2027-02-24", "amount": "1240.00", "vat": "251.95",
      "title": "1042 Club room renovation", "counterparty": "Asunto Oy Koivurinne", "status": "partially_paid", "probability": null,
      "url": "https://invoices.example.com/invoices/12"
    }
  ],
  "covers": [
    {
      "by": "invoice:12", "app": "quotation-calculator", "source": "quote:42", "amount": "1867.44", "date": "2027-02-24",
      "title": "1042 Asunto Oy Koivurinne", "url": "https://invoices.example.com/invoices/12"
    }
  ]
}
```

- **`items`** has what is still open of each unpaid invoice, with VAT, on its due date, or on today when that has passed. `vat`
  is its share of the open amount. Payments and credits reduce it, and a paid invoice is not there. Drafts are not there.
- **`covers`** tells how much of a record of another app is on issued invoices, with VAT and less the credits, so that the
  same income is not counted twice. It is there whatever the period is, and also after the invoice has been paid. Only rows
  that came from the record count. A draft, a wholly credited invoice and example data cover nothing.
- A cover's `date` is the due date of the invoice, and `title` its number and customer.
- `item` is one payment of a repeating record, such as `contract:17:2027-02-01`. It is given when the `rows[].id` of the draft was the
  id of the payment: the same as `source.id`, or `source.id`, a colon and something more. An invoice for several payments has a cover
  for each, and together they are as much as the invoice. Other rows of the record, such as those of a quotation, have a cover
  without `item`.
- An item has no `origin`. By the contract a cover also reaches records whose `origin` is the covered record, so an invoice
  that named its quotation there could be covered by itself.
- At most 2000 of both.

## Recorded payments

`GET /api/suite/recorded-payments?from=2027-02-01&to=2027-02-28`, at most 731 days: the payments that have been recorded on
invoices, so that Cashflow Planner can take them to the actual payments.

```json
{
  "contract": 1,
  "app": "invoicing",
  "name": "Invoicing",
  "currency": "EUR",
  "more": false,
  "items": [
    {
      "id": "payment:0c9f5f0e-6a53-4c0a-9f8b-1f2d3c4b5a69", "source": "invoice:12", "direction": "in", "date": "2027-02-12", "amount": "600.00",
      "title": "1042 Club room renovation", "counterparty": "Asunto Oy Koivurinne", "url": "https://invoices.example.com/invoices/12"
    }
  ]
}
```

- Each payment of an invoice is an item of its own, by the day of the payment and the newest first. `direction` is `out` for money
  that was paid back.
- **`id` never changes** and is never used for another payment. A payment that was removed is not there any more. A wrong payment is
  corrected by removing it and recording the right one, which has a new id.
- The note of the payment is not told. At most 2000 payments; `more` is `true` when there were more.

## Invoiced hours

`GET /api/suite/invoiced-time?from=2027-01-01&to=2027-01-31`, the days of the work with both included, at most 366 days:

```json
{
  "contract": 1,
  "app": "invoicing",
  "name": "Invoicing",
  "more": false,
  "items": [
    {
      "entry": "entry:9b0c1b1e-3d55-4a57-9a35-2f6a6a4f1f10", "version": 3, "status": "issued",
      "invoice": { "id": "invoice:31", "title": "1031 Asunto Oy Koivurinne", "url": "https://invoices.example.com/invoices/31" }
    }
  ]
}
```

- **`items`** has the entries of Timesheet that are on an invoice now, by day, and each only once. `version` is the entry's version
  when it was taken. `status` is `draft` or `issued`, also when the invoice has been paid or credited.
- An entry that was freed, by deleting the draft or by a credit note with that choice, is not there. Entries on example invoices are
  not there either.
- At most 5000 entries, about 1.5 MB. `more` is `true` when there were more: the later days are then missing, so ask for a shorter
  period and do not take the missing entries as not invoiced.
- The `title` is the number and the customer. There are no amounts, descriptions or names of people: the name is left out for a
  private person, and for a customer who is neither in the register nor has a business ID. A draft without a name is `Draft: #31`.

## Invoices of a record of another app

`GET /api/suite/source-invoices?app=contract-reminder&id=contract:17`, the `source` that the drafts were made with:

```json
{
  "contract": 1,
  "app": "invoicing",
  "name": "Invoicing",
  "more": false,
  "items": [
    {
      "row": "contract:17:2027-02-01", "status": "issued",
      "invoice": { "id": "invoice:31", "title": "1031 Maintenance", "url": "https://invoices.example.com/invoices/31" }
    }
  ]
}
```

- **`items`** has the rows of the record that are on an invoice now, the newest invoice first. `row` is the `rows[].id` that the other
  app gave, and `status` is that of the invoice: `draft`, `issued`, `partially_paid`, `overdue` or `paid`.
- A row whose draft was deleted or that has been credited in full is not there, and can be sent again. A row that was sent again
  on purpose with `repeat` is there once for each invoice.
- Example invoices are not there. There are no amounts and no details of the customer.
- At most 2000 rows; `more` is `true` when there were more. Without an `app` and an `id` of a right form the answer is `400`.

## Example data

`POST /api/suite/demo?tz=Europe/Helsinki` adds three fictitious customers with an overdue, a due, a partly paid, a partly
credited and a paid invoice and a draft, in the language of the request, and replaces an earlier set. `DELETE` removes it.
Only marked rows are removed.

Example invoices never take a number of the real series: they are `DEMO-1`, `DEMO-2` and so on (`ESIM-1` in Finnish), and
their PDF says that they are not real. They are not in the reports, the CSV files, the export, the sums of projects,
or the invoiced hours. The numbers of the dashboard and the expected payments have them, so that there is something to see.

The seller and the customers are those of the example company that the suite's apps share. The draft is for the first part of
the club room renovation (*Kerhohuoneen remontti*): the materials of the example quotation in Quotation Calculator. Every
answer has its address in `demo.records` as `invoice-clubroom`, when it is there.

`PUT /api/suite/demo/links` with `{"links": {"<key>": "https://…"}}` gives the example data the addresses of the other apps'
examples:

| Key | Where it is shown |
| --- | --- |
| `customer-koivurinne` | The example customer Koivurinne, and the draft |
| `project-clubroom` | The project of the draft |
| `quotation-clubroom` | The record that the draft was made from |

The number at the end of an address is the record's id there (`…/quotes/4` is `quote:4`), so once the draft has been issued
it covers its part of that quotation in the forecast, as a real invoice does. Other keys, addresses without such a number and
addresses of more than 500 characters are ignored. After it has been issued the invoice does not change. A body of another
shape, more than 100 links, or an address that is not `http` or `https` or has more than 2000 characters is a `400`. Real
records are never changed.

## Export and import

`GET /api/suite/export` answers a document of the format `invoicing-suite-export`, version 1:

| Part | Contents |
| --- | --- |
| `users` | `ref`, `email`, `name`, `active` and `prefs` (`locale`, `timeZone`) |
| `data.settings` | `seller`, `timeZone`, `paymentTermDays`, `numberPrefix`, `nextNumber` |
| `data.vatRates` | `rate`, `validFrom`, `validTo` |
| `data.customers` | As on the customers page, with the link to another app in `source` |
| `data.invoices` | Drafts, invoices and credit notes with `buyer`, `seller`, `rows` (with their `hours`, which also have the journeys of Mileage Tracker, with `minutes` 0), `vatTotals`, `payments` (also the removed ones), the `requests` that made drafts, and `pdf`: the file of an issued invoice in Base64 with its `sha256` |
| `data.audit` | The audit log, except the exports, imports and example data of this installation |

Passwords, sessions, single sign-on subjects, roles and example data are never in it. **The document contains personal
data and trade secrets:** keep it encrypted and delete it when it is no longer needed. Every export and import is in the audit
log.

`POST /api/suite/import` takes `{"contract": 1, "exportId": "...", "document": {...}, "urlRewrites": [...]}` of at most
128 MB into an app without customers and invoices. Example data does not count and is removed. The seller's details, the VAT
rates and the numbering are replaced by those of the document. The whole document is checked first, also that the numbers
have no gaps, that the totals fit together and that every PDF matches its checksum, and nothing is written if anything is
wrong.

- People are matched by email address. New ones get the role *Viewer* and no password; their role comes at the first
  sign-in.
- Records keep their ids. People do not, and the audit log is changed to match.
- `urlRewrites` apply to the links to other apps.
- **The PDF files make the document large**, about 60 kB for each issued invoice in Base64. A document of about two thousand
  invoices is near the limit. Then move the database itself: see [Backup and restore](../README.md#backup-and-restore).

| Status | `error` | When |
| --- | --- | --- |
| 400 | `unsupported_format` | Another format, or a newer version. |
| 400 | `invalid_document` | `detail` tells what is wrong, in English. |
| 409 | `not_empty` | `blocking` has the number of records of each kind. |
