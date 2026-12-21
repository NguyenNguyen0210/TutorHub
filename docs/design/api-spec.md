# API documentation

[Back to TutorHub](../../README.md) | [Docs Hub](../README.md) | [Local setup](../development/setup.md)

The local API base URL is `http://localhost:5129/api/v1`. [Swagger UI](http://localhost:5129/swagger) is available in Development and describes request bodies, responses, and authorization requirements.

## Authentication

1. Call `POST /api/v1/auth/login` with the email and password of a registered account.
2. Use the returned `data.accessToken` in `Authorization: Bearer <access-token>` for protected requests. In Swagger's **Authorize** dialog, paste only the token; Swagger adds the prefix.
3. Call `POST /api/v1/auth/refresh` with the refresh token when needed. Refresh tokens rotate; retain the new token pair returned by the API.
4. Call `POST /api/v1/auth/logout` with the refresh token to revoke it. Protected operations also enforce student, tutor, or administrator permissions.

## Endpoint groups

Paths below are relative to `/api/v1`; consult Swagger for individual operations and permissions.

| Group | Paths | Purpose |
| --- | --- | --- |
| Authentication | `/auth` | Registration, login, token refresh, password recovery, optional Google sign-in. |
| Discovery | `/tutors`, `/services`, `/subjects`, `/categories`, `/wishlist` | Tutor profiles, learning packages, catalog data, and idempotent wishlist (`GET`, `GET /ids`, `PUT /{itemType}/{itemId}`, `DELETE /{itemType}/{itemId}`). |
| Learning | `/bookings`, `/enrollments`, `/sessions` | Package reservations, enrollments, and lesson scheduling. |
| Finance | `/payments`, `/wallets/me`, `/transactions`, `/disputes` | VNPay payments, wallet balances, transactions, and disputes. |
| Communication | `/conversations`, `/notifications`, `/media` | Messaging, notifications, and uploaded media. |
| Administration | `/admin` | Moderation, disputes, withdrawals, platform settings, and audit records. |

## Development payment simulator

In Development, `POST /api/v1/dev/payments/simulate-ipn` accepts a holding booking ID and a payment outcome:

```json
{
  "bookingId": "<booking-guid>",
  "success": true
}
```

The endpoint signs a VNPay-shaped callback and sends it through the payment webhook handler, exercising enrollment activation and escrow funding. It is unavailable outside Development and does not replace the VNPay or R2 startup settings. Use it with local test data.

## Further documentation

- [Functional requirements](../requirements/functional-requirements.md)
- [Product requirements](../requirements/prd.md)
- [User stories](../requirements/user-stories.md)
- [OpenAPI snapshot](openapi.json) — use the running API's Swagger UI for its current contract.

## Enrollment detail

`GET /api/v1/enrollments/{id}` returns `EnrollmentDetailDto` to participants and admins. It adds studentName, tutorName, nullable studentAvatarUrl and tutorAvatarUrl, releasedAmount and refundedAmount to the enrollment fields. Released tuition is gross before platform fees. Refunds exclude returned excess payments. A split settlement contributes only the tutor gross to released tuition.

Cancellation and tutor-cannot-continue POSTs still return `EnrollmentDto`. Refresh the detail GET after success to read current totals. Regenerate [openapi.json](openapi.json) from `/swagger/v1/swagger.json` on the Development API when contracts change.

## Tutor professional history

All paths use the /api/v1 prefix. See [OpenAPI](openapi.json) for request schemas.

| Method | Route | Authorization and effect |
| --- | --- | --- |
| GET | /tutors/me/resume | Approved tutor sees their entries, including pending and rejected submissions |
| POST | /tutors/me/educations or /tutors/me/certifications | Submit private Certificate media ID and optional replacesId for a pending review |
| DELETE | /tutors/me/qualifications/{kind}/{id} | Withdraw a pending item or remove an approved entry from publication |
| POST | /tutors/me/experiences | Publish self-reported work experience |
| PUT, DELETE | /tutors/me/experiences/{id} | Owner edits or removes experience |
| GET | /admin/tutor-qualifications | Admin sees the oldest 100 pending submissions |
| POST | /admin/tutor-qualifications/{kind}/{id}/review | Admin submits approve and a mandatory reason for rejection |

The kind path segment accepts educations or certifications. A duplicate review or a second pending revision returns 409. GET /tutors/{id} exposes only public credential fields and self-reported experiences. Evidence and review comments remain private.
