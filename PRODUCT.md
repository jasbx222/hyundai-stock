# Product

<!-- impeccable:product-schema 1 -->

## Platform

web

## Users

Staff of Hyundai Motors Iraq who run and follow physical stock counts, working on office or warehouse computers in an Arabic (RTL) dashboard: the accounts manager (opens sessions, imports shipment files), accountants (variances and money), warehouse managers (their stock, no prices), spare-parts managers, admins, and the main and super admins. Field employees count with a separate mobile app and are not users of the dashboard.

Shipment pages (confirmed): used by accountants and warehouse staff on a computer.

## Product Purpose

Hyundai Iraq stock-count system. The dashboard sets up the count (annual and monthly sessions from Excel files) and follows it: who counted what, variances (shortage and surplus), recounts, missing-part requests, vehicles scanned by VIN. A REST API feeds the field mobile app.

New: «جرد الشحنات», counting incoming shipments. A shipment Excel file (Invoice No, Case No, part, name, quantity, optional prices) is imported; employees count each part per case from the app; the report per shipment shows counted and uncounted lines, shortage and surplus.

## Operating Context

- Shipments are identified by invoice number (e.g. S6KA0580). A file can hold several invoices (about 960 lines and 70 cases for two invoices).
- Shipment counting has no warehouse location and is not tied to the annual or monthly session.
- Prices are visible to accountant, accounts manager and main admin only. Warehouse roles and the super admin never see prices; the mobile app counts blind (no shipped quantity, no price).
- Production runs on SQL Server 2014 and Cloudflare Containers; user-facing strings are Iraqi-dialect Arabic.

## Capabilities and Constraints

- Excel import of the Hyundai Sea Shipment file as delivered (Packing List sheet for lines, Invoice sheet for prices). Repeated parts in one case are merged.
- A shipment cannot be imported twice. A line is counted once; another employee is told who counted it.
- Open decisions: who may upload (assumed accounts manager and main admin); GPS is not required for shipment counts.

## Brand Commitments

The existing Hyundai dashboard look is binding for these pages (confirmed): same colours, tables, cards, badges, modals and navigation as the rest of the dashboard.

## Evidence on Hand

Real sample files supplied by the client (not in the repo): a Sea Shipment workbook with two invoices, and the "Invoice Format For Counting Shipment" workbook. Their data is business-confidential and must not be committed.

## Product Principles

1. The count is blind for the counter; money is visible only to accounts.
2. One truth per line: counted once, merged duplicates, imported once.
3. A report answers "what is counted, what is missing, what is extra" at a glance.
4. Extend the existing dashboard; do not fork its design language.

## Accessibility & Inclusion

Arabic first, RTL, readable on standard office screens; numbers and part codes stay left-to-right inside RTL text.
