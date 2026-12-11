# Chitrio Store

Source code of the storefront theme and modules that power shops on `*.shop.chitrio.com`.

Chitrio Store is built on [Smartstore](https://github.com/smartstore/Smartstore) (Community Edition, GNU AGPL v3), pinned at commit `a2f6bb938`. Everything in this repository is our modification of, or addition to, that software and is published under the same licence, as section 13 of the AGPL requires.

## What is here
- `themes/Chitrio`: child theme of Flex (mobile-first storefront, Hindi and English).
- `modules/Chitrio.Storefront`: shop settings (hero, announcement, WhatsApp button, shop type).
- `modules/Chitrio.Checkout`: one-page India checkout, pincode lookup, order on WhatsApp.
- `modules/Chitrio.Razorpay`: Razorpay payments (each shop uses its own Razorpay account).
- `modules/Chitrio.Commerce`: COD rules, GST invoices, pincode delivery, Shiprocket.
- `modules/Chitrio.WhatsApp`: WhatsApp order alerts and cart reminders.
- `modules/Chitrio.AI`: product descriptions and photos through the Chitrio API.
- `modules/Chitrio.Easy`: simple phone-first admin for shop owners.
- `modules/Chitrio.ReviewCard`: Google review card for the shop's own customers (QR counter card and table tent, WhatsApp message and image, optional "review us" link). Honest reviews only.
- `modules/Chitrio.Admin`: Chitrio look for the full admin (logo, colours, phone app shell with bottom tabs, simple menu, Hindi labels, About page with this source link).

## Build
Copy the module folders into `src/Smartstore.Modules/` of a Smartstore checkout at the commit above, then build each module project. Copy `themes/Chitrio` into `src/Smartstore.Web/Themes/`.

## Licence
GNU Affero General Public License v3.0, see [LICENSE](LICENSE). "Smartstore" is a trademark of SmartStore AG; this project is not affiliated with or endorsed by SmartStore AG.
