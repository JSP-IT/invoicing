# Calculation rules

How Invoicing counts the amounts of an invoice and a credit note. The rules are in
[`src/Invoicing.Core`](../src/Invoicing.Core), and the tests in
[`tests/Invoicing.Core.Tests`](../tests/Invoicing.Core.Tests) cover them.

## Principles

- **Exact decimals.** Every amount, quantity and percentage is a .NET `decimal`. Floating-point numbers are never used. The
  database stores them as whole numbers: amounts as cents, and the others as ten-thousandths.
- **Halves away from zero.** 0.125 is rounded to 0.13, and −0.125 to −0.13.
- **Rounded only at the steps below.** The totals are sums of rounded amounts, so what is printed always adds up.
- **Euros**, with two decimals. Quantities, unit prices and percentages have at most four.

## Rows

```
gross amount = round(quantity × unit price)
row amount   = gross amount − round(gross amount × discount % / 100)
```

A quantity or a price can be negative, for example for a discount of the whole invoice. The total of an invoice must be more
than zero when it is issued.

## VAT and totals

VAT is counted **once for each rate**, on the sum of its rows, and rounded once. Counting it row by row would give another
sum.

| Prices | VAT of a rate | Net of a rate |
| --- | --- | --- |
| Without VAT | `round(sum × rate / 100)` | the sum |
| With VAT | `round(sum × rate / (100 + rate))` | `sum − VAT` |

The total to pay is the sum of net and VAT over all rates. Rows without VAT (exempt, reverse charge, EU supply) have totals of
their own and no VAT. When the prices include VAT, the PDF also shows the unit price without it, to at most four decimals; that
number is only for information, and no total is counted from it.

**Example**, prices without VAT: 24 h × 62.00 = 1,488.00 and 1 × 99.995 with a discount of 10 % = 100.00 − 10.00 = 90.00. VAT of
25.5 % on 1,578.00 is 402.39, and the total 1,980.39.

## VAT rates

An administrator keeps the rates with the days they are in force. The rate of a row must be in force on the day of delivery, or
on the date of the invoice when there is no day of delivery. An issued invoice keeps its rates when the list changes. A new
installation has the Finnish rates of 1 January 2026; **check them before use**, because the app does not follow changes of the
law.

## Credits

A credit note takes an amount of each row, never more than is left of it after earlier credits. The VAT is counted from the
credited rows as above, with two exceptions that keep the cents right:

- When nothing is left of a rate, its VAT is exactly what is left of the VAT of the invoice. Credits in several parts therefore
  always add up to the invoice.
- A cent of rounding never makes the net or the VAT more than what is left.

A credit note has negative amounts, a number of the same series, and a reason.

## Open amount and status

```
open = total − credits − payments that have not been removed
```

| Status | When |
| --- | --- |
| Draft | Not issued. No number. |
| Issued | Nothing or a part has been credited, and nothing paid. |
| Partly paid | Something has been paid, and something is open. |
| Paid | Nothing is open, and the invoice has not been credited as a whole. |
| Credited | The whole invoice has been credited. |
| Overdue | Something is open after the due date. Counted from the date, never stored. |

A payment cannot be more than what is open. When a credit makes the open amount negative, too much has been paid, and money paid
back is recorded as a negative payment of at most that amount.
