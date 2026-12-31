# Finnish invoice requirements

What the Finnish VAT Act asks of an invoice, and how Invoicing covers it. **This is not legal or tax advice, and it is not a
statement that your invoices follow the law.** It was read from the sources below in December 2026, by the developers and not by a
tax expert. You are responsible for your invoices: go through the [list at the end](#what-you-must-check-yourself), and ask your
accountant or the Tax Administration when you are not sure.

## Sources

| | Source |
| --- | --- |
| **AVL** | The Finnish VAT Act (arvonlisäverolaki 1501/1993), sections 209 b–209 r: <https://www.finlex.fi/fi/lainsaadanto/1993/1501> |
| **Guide** | Finnish Tax Administration, *Laskutusvaatimukset arvonlisäverotuksessa* (VH/3634/00.01.00/2023): <https://www.vero.fi/syventavat-vero-ohjeet/ohje-hakusivu/48090/laskutusvaatimukset-arvonlisaverotuksessa3/> |
| **Rates** | Finnish Tax Administration, *Rates of VAT*: <https://www.vero.fi/en/businesses-and-corporations/taxes-and-charges/vat/rates-of-vat/> |
| **Reference** | Finance Finland, *Forming a Finnish reference number*: <https://www.finanssiala.fi/wp-content/uploads/2021/03/Forming_a_Finnish_reference_number.pdf> |
| **Bar code** | Finance Finland, *Pankkiviivakoodi-opas*, version 5.3: <https://www.finanssiala.fi/wp-content/uploads/2021/03/Pankkiviivakoodi-opas.pdf> |

## What must be on the invoice (AVL section 209 e)

| Requirement | Source | In Invoicing |
| --- | --- | --- |
| Date of the invoice | AVL 209 e, Guide | The day of issuing in the organisation's time zone. It cannot be chosen. |
| A running number that identifies the invoice; a missing one can be noticed | AVL 209 e, Guide | One series for invoices and credit notes, given when the invoice is issued. The database refuses a gap and a number given twice. Drafts have no number. |
| Business ID or VAT ID of the seller | AVL 209 e, Guide | The business ID is required before issuing. The VAT ID is printed when it has been given in the settings. |
| VAT ID of the buyer, for reverse charge and EU supply | AVL 209 e | Required before issuing, together with the seller's VAT ID. The app does not check that the number is valid: use the VIES service. |
| Names and addresses of the seller and the buyer | AVL 209 e | Required before issuing. |
| Amount and kind of the goods or services | AVL 209 e | Name, description, quantity and unit of each row. The name is required. |
| Day of delivery, or of an advance payment, when it is not the date of the invoice | AVL 209 e | A day or a period. Without it, the date of the invoice is meant. There is no separate kind for an advance payment: write it in the text of the invoice. |
| Taxable amount by rate or exemption, unit price without VAT, and discounts that are not in the unit price | AVL 209 e | A total for each rate and kind. The unit price without VAT is always printed, also when the prices include it. The discount has a column of its own. |
| VAT rate | AVL 209 e, Rates | For each row. The rate must be in force on the day of delivery, by the list in the settings. |
| Amount of VAT, in euros | AVL 209 e, Guide | For each rate and in total, to cents. See the [calculation rules](calculations.md). Invoices are always in euros. |
| The reason for no VAT | AVL 209 e, Guide | The person writes it, for example the section of the act. It is required before issuing. |
| "Käännetty verovelvollisuus" (reverse charge) | AVL 209 e | Printed when a row has reverse charge. |
| Intra-Community supply | AVL 209 e, 72 a | Printed with the section of the act. |
| An unambiguous reference to the invoice that is changed | AVL 209 e, Guide | A credit note has the number and the date of the invoice, and the reason. |
| No VAT when the seller is not in the VAT register | Guide | Set in the settings. Then no row can have VAT, and the invoice says why. |

## What the app does not have

| Requirement | Source | |
| --- | --- | --- |
| "Itselaskutus" (the buyer makes the invoice) | AVL 209 e | Not supported. |
| New means of transport; margin schemes for used goods, art, antiques and travel agencies; investment gold | AVL 209 e | Not supported. The app has no fields or marks for them. |
| VAT group, representative of a foreign seller | AVL, Guide | No fields of their own. |
| Simplified invoices of at most 400 euros | AVL 209 f | Not needed: every invoice has the full details. |
| Invoices in other currencies | Guide | Not supported. |
| Structured electronic invoices (Finvoice, TEAPPSXML, EN 16931) | – | Not supported. The app makes a PDF and sends nothing. |

## Keeping the invoices

| Requirement | Source | In Invoicing |
| --- | --- | --- |
| The origin, the content and the readability stay unchanged | AVL 209 g | An issued invoice, its rows, its totals and its PDF cannot be changed or deleted, and the database refuses it too. The PDF is the file made at issuing, and its SHA-256 is checked every time it is opened. A person who controls the server can still get around this, so keep backups elsewhere. |
| Kept at least six years, and 13 years for real estate investments, counted as the act tells | AVL 209 n–209 o, Guide | The app never deletes issued invoices. **Backups and their retention are yours.** |

The sections above are about VAT. Accounting, consumer, debt collection and trade register law have requirements of their own.

## Reference number and bar code

The reference number is made of the running number and a check digit (weights 7, 3 and 1 from the right, up to the next ten), and
tested with the example of the guide. For a Finnish IBAN the PDF also has the 54 digits of the bank bar code (version 4) as text,
which many banks take as a "virtual bar code". There is **no graphic bar code**. The numbers have not been tried in a real bank.

## What you must check yourself

- That the seller's name, address, business ID, VAT ID and IBAN are right, and whether you are in the VAT register.
- That the VAT rates and their days are in force, and that each row has the right rate.
- That reverse charge, EU supply or an exemption is really allowed for the sale, and that the reason you wrote is right.
- That the customer's VAT ID is valid.
- That the day of delivery is right, also for an advance payment.
- That your line of business has no requirements that the app does not cover.
- That backups are made, kept long enough and can be read.
- That the invoice reaches the customer: the app does not send it.
