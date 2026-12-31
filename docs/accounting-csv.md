# CSV files for accounting

The page **Reports** has two files for a period of at most three years: invoices with credit notes, and payments. They are meant
for reading into a spreadsheet or an accounting program that takes CSV. No accounting program has been tested.

- UTF-8 with a byte order mark, and lines that end with CR LF.
- In the language of the page: in Finnish the separator is `;` and the decimal mark `,`, in English `,` and `.`.
- Dates are `YYYY-MM-DD`. Amounts have no thousands separators and no currency sign, and a minus is a hyphen.
- **Formulas:** a text that a spreadsheet could run, one that begins with `=`, `+`, `-`, `@`, a tab or a line break, also after
  spaces, gets an apostrophe before it. Amounts never get one.
- Drafts and example data are not in the files.

## Invoices and credit notes

By the date of the invoice. **One line for each VAT rate of each invoice**, so sum the lines and do not count them.

| English | Finnish | Contents |
| --- | --- | --- |
| Number | Numero | The number of the invoice or credit note |
| Type | Laji | `Invoice` or `Credit note` (`Lasku`, `Hyvityslasku`) |
| Date | Päiväys | The date of the invoice |
| Date of delivery | Toimituspäivä | The day of delivery, or the date of the invoice when they are the same |
| Due date | Eräpäivä | |
| Customer, Customer number, Business ID | Asiakas, Asiakasnumero, Y-tunnus | As on the invoice |
| Title, Project | Aihe, Projekti | |
| VAT treatment | Verokohtelu | VAT, no VAT, reverse charge or EU supply |
| VAT % | ALV % | Empty when there is no VAT |
| Without VAT, VAT, With VAT | Veroton, Vero, Verollinen | Negative on a credit note |
| Currency | Valuutta | `EUR` |
| Reference number | Viitenumero | |
| Credits invoice | Hyvittää laskun | On a credit note, the number of the invoice |

## Payments

By the payment date. A payment that was removed is not there; the audit log has it.

| English | Finnish | Contents |
| --- | --- | --- |
| Payment date | Maksupäivä | |
| Amount, Currency | Summa, Valuutta | With VAT. Negative for money paid back |
| Number | Numero | The invoice |
| Customer, Customer number, Reference number | Asiakas, Asiakasnumero, Viitenumero | As on the invoice |
| Note, Recorded by | Huomautus, Kirjaaja | |
