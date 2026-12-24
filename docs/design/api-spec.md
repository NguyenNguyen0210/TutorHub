# API documentation

[Back to TutorHub](../../README.md) | [Docs Hub](../README.md) | [Local setup](../development/setup.md)

The local API base URL is `http://localhost:5129/api/v1`. [Swagger UI](http://localhost:5129/swagger) is available in Development and describes request bodies, responses, and authorization requirements.

## Idempotency

Send `Idempotency-Key` (1-128 characters) on `POST /api/v1/bookings` and all operations marked with this required header in Swagger. The API also accepts `X-Idempotency-Key`. Missing or blank keys return HTTP 400. Reuse the key for retries of the same request and generate a new key for a new operation.

To check an uncertain request, call `GET /api/v1/idempotency/outcome?endpoint=/api/v1/wallets/me/withdrawals` with the original `Idempotency-Key` and a bearer token. Supply the exact original POST path in `endpoint`. The key stays out of the URL. Admin operations require an admin account. The response is not cacheable.

| `data.state` | Client action |
|---|---|
| `applied` | Show the original `resultId` and clear the pending intent. For VNPay this identifies the payment attempt only. Continue via `paymentUrl` only when returned. |
| `notApplied` | The original request ended without the business write. Ask before starting a new request with a fresh key. |
| `processing` | Keep the key and check again later. |
| `unknown` | Keep the key. Check again or contact support. Missing, legacy and mismatched records cannot authorize a restart. |

Response replay expires after 24 hours for ordinary requests and one hour for VNPay URL creation. A gateway link may expire sooner. Lookup remains available for new receipts after response cleanup.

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
