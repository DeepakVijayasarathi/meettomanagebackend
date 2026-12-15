# Meet to Manage: public API for academies (all tenants)

Written for: developers at an academy (or its web agency) connecting the academy's website, chatbot or CRM to its
Meet to Manage workspace.

These endpoints need **no login and no API key**. They are the same public calls the academy's own demo-booking and
course pages use. Everything is scoped to one academy by its tenant code.

## Base URL and tenant

```
https://api.meettomanage.cloud/t/<tenant-code>/api/...
```

`<tenant-code>` is the academy's code (for example `owlphonics`), the same code in its login address
`https://meettomanage.cloud/t/<tenant-code>/login`. A request without the `/t/<tenant-code>` prefix is rejected with `400`.

- All bodies are JSON (`Content-Type: application/json`). All times are **UTC**, ISO 8601 (`2026-12-20T10:30:00Z`).
- Ids are GUIDs.
- Errors come back as JSON. `detail` is a readable message. Validation errors (400) list the failing fields in `errors`.
- `429` means the rate limit was hit. Wait and retry.

### Calling from a browser vs. from a server

The API only accepts browser (CORS) requests from the platform's own site. So:

- **Server-to-server** (a CRM, chatbot, WordPress PHP, Zapier/Make, your own backend): call the endpoints directly.
- **Inside a web page on the academy's own website:** do not call the API from JavaScript. Use the ready-made
  form instead: paste the embed code from **Platform admin, Tenants, Configure** (or the link
  `https://meettomanage.cloud/t/<tenant-code>/embed/book-demo`) in an `<iframe>`.

## Courses and plans

### `GET /t/<code>/api/store/plans`

The academy's public course catalogue.

```json
[
  {
    "id": "3f2a...",
    "name": "Phonics Starter, 8 classes",
    "courseName": "Phonics",
    "billingType": "...",
    "billingCycle": "...",
    "price": 2400.0,
    "currency": "INR",
    "sessionsIncluded": 8
  }
]
```

`billingType` and `billingCycle` are enum names, returned as strings. `currency` is the academy's billing currency
(`INR` or `USD`), and `price` is in it. Show it next to the price rather than assuming rupees.

### `GET /t/<code>/api/store/departments`

Active departments (subjects) only, for filtering demo times.

```json
[ { "id": "9b1c...", "name": "Phonics", "description": "...", "isActive": true } ]
```

## Discount codes

### `POST /t/<code>/api/store/discount-codes/check`

Checks a promo code against a course plan and returns the price with the discount. It is **read-only**: it never uses
the code up. The code is only redeemed when the family's invoice is created. Rate limit: 10 requests per 10 minutes
per IP.

| Field | Type | Required |
|---|---|---|
| `code` | string (≤32), not case sensitive | yes |
| `packagePlanId` | guid (a plan `id` from `/store/plans`) | yes |

Valid code, response `200`:

```json
{ "valid": true, "message": null, "code": "WELCOME25", "percentOff": 25.0, "amountOff": null,
  "originalPrice": 2000.0, "discountAmount": 500.0, "finalPrice": 1500.0, "currency": "INR" }
```

Unknown, switched off, expired, fully used or wrong-course codes all return the **same** answer, so codes can't be guessed:

```json
{ "valid": false, "message": "That code isn't valid or doesn't apply to this course.",
  "originalPrice": 2000.0, "discountAmount": 0.0, "finalPrice": 2000.0, "currency": "INR" }
```

`404` if the plan no longer exists. A family's once-per-family limit can only be checked when their invoice exists, so a
code that passes here can still be refused at that point.

```bash
curl -X POST "https://api.meettomanage.cloud/t/owlphonics/api/store/discount-codes/check" \
  -H "Content-Type: application/json" \
  -d '{"code":"WELCOME25","packagePlanId":"<plan id>"}'
```

Codes themselves are created and managed by the academy's admin on the **Discounts** page (`/t/<code>/admin/discounts`).

## Demo classes

### `GET /t/<code>/api/store/demo-availability?date=YYYY-MM-DD[&departmentId=<guid>]`

Free 30-minute demo start times on a day (at least one matching teacher is free). Rate limit: 60 requests per
10 minutes per IP.

```json
[ { "startAtUtc": "2026-12-20T10:30:00Z", "endAtUtc": "2026-12-20T11:00:00Z" } ]
```

### `POST /t/<code>/api/store/demo-bookings`

Books a free demo. No account is needed and a teacher is assigned automatically. The booking appears in the academy's
**Demo Bookings** list. Rate limit: 5 requests per 10 minutes per IP.

| Field | Type | Required | Notes |
|---|---|---|---|
| `parentName` | string (≤150) | yes | |
| `parentEmail` | string (≤256) | yes | valid email |
| `parentPhone` | string (≤20) | yes | |
| `childName` | string (≤150) | yes | |
| `childAge` | integer 1 to 25 | no | |
| `departmentId` | guid | no | from `/store/departments` |
| `preferredStartAtUtc` | datetime (UTC) | yes | pick one of the times from `demo-availability` |

Response `201`:

```json
{ "id": "c0de...", "scheduledStartAtUtc": "2026-12-20T10:30:00Z", "scheduledEndAtUtc": "2026-12-20T11:00:00Z" }
```

```bash
curl -X POST "https://api.meettomanage.cloud/t/owlphonics/api/store/demo-bookings" \
  -H "Content-Type: application/json" \
  -d '{"parentName":"Asha","parentEmail":"asha@example.com","parentPhone":"9876543210",
       "childName":"Ravi","childAge":6,"preferredStartAtUtc":"2026-12-20T10:30:00Z"}'
```

## Enquiries

### `POST /t/<code>/api/store/inquiries`

"I'm interested in this course" lead for the admissions team. Rate limit: 5 requests per 10 minutes per IP. The
academy follows up from **Store inquiries**.

| Field | Type | Required |
|---|---|---|
| `packagePlanId` | guid (a plan `id` from `/store/plans`) | yes |
| `parentName` | string (≤150) | yes |
| `parentEmail` | string | yes |
| `parentPhone` | string (≤20) | yes |
| `childName` | string (≤150) | yes |
| `childAge` | integer 1 to 25 | no |
| `notes` | string (≤1000) | no |

Response `201` returns the saved inquiry (`id`, `planName`, `status`, `createdAtUtc`, and the fields you sent).

## Branding and trust

### `GET /t/<code>/api/settings/public`

The academy's public settings (name, logo, colours). Returns a list of `{ key, value, ... }` items.

### `GET /t/<code>/api/reviews/aggregate-rating`, `/api/reviews/public`, `/api/reviews/latest`

Public parent reviews and the average rating, for showing social proof on a website.

### `GET /t/<code>/api/certificates/verify/{code}`

Checks a certificate from its code or QR. Shows only the student's first name and initial, the course and the date. Returns `404`
when no certificate matches.

## Not available yet

- **Authenticated API with keys** (reading students, classes, invoices). Today those need a signed-in academy user and are
  not offered to outside developers.
- **Webhooks** (pushing a new booking or inquiry to your system).
- **Browser calls from other websites** (see "Calling from a browser" above).

Ask the platform team if you need one of these for your academy.
