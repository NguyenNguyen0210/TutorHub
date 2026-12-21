# TutorHub Documentation Hub

[Back to Repository README](../README.md)

Welcome to the central documentation for **TutorHub**, structured as **Docs as Code** across the software lifecycle.

---

## 1. Requirements & Analysis (`docs/requirements/`)
| Document | Purpose |
| --- | --- |
| [PRD](requirements/prd.md) | Product requirements, target users, and business scope |
| [Functional Requirements](requirements/functional-requirements.md) | Detailed functional specifications across Student, Tutor, and Admin flows |
| [User Stories](requirements/user-stories.md) | User stories and acceptance criteria |
| [Glossary](requirements/glossary.md) | Shared domain vocabulary (Booking, Enrollment, Grace Period, Escrow, Session Reminder, etc.) |

## 2. Design & Architecture (`docs/design/` & `docs/adr/`)
| Document | Purpose |
| --- | --- |
| [Architecture Overview](design/architecture.md) | System architecture, Clean Architecture + VSA layout, dependency rules |
| [Database Design](design/database-design.md) | PostgreSQL ERD, money precision, check constraints, partial unique indexes, triggers |
| [API Specification](design/api-spec.md) | REST endpoint groups, authentication, Dev payment simulator |
| [OpenAPI Snapshot](design/openapi.json) | Static OpenAPI JSON snapshot |
| [UI/UX Design System](design/ui-ux.md) | Design System v3 tokens, typography, and layout principles |
| [Threat Model](design/threat-model.md) | Attack surfaces, auth/payment/upload mitigations, and security invariants |
| Architecture Decision Records | [0001 Clean Architecture](adr/0001-clean-architecture.md) · [0002 VSA](adr/0002-vertical-slice-architecture.md) · [0003 CQRS & MediatR](adr/0003-cqrs-and-mediatr.md) · [0004 Postgres Concurrency](adr/0004-postgresql-concurrency.md) · [0005 Outbox (superseded)](adr/0005-outbox-pattern.md) · [0006 Idempotency](adr/0006-payment-idempotency.md) · [0007 Structured Logging](adr/0007-structured-logging.md) · [0008 Notifications](adr/0008-direct-notifications.md) |

## 3. Development (`docs/development/`)
| Document | Purpose |
| --- | --- |
| [Local Setup & Configuration](development/setup.md) | Prerequisites, `.env`, migrations, running API & Vite frontend |
| [Coding Standards](development/coding-standards.md) | Backend Clean Arch + VSA conventions, Frontend feature-based conventions, logging rules |
| [Testing Guide](development/testing.md) | Unit, Architecture, Integration, and Frontend test suites |
| [Git Workflow](development/git-workflow.md) | Branching, Conventional Commits, PR & CI expectations |

## 4. Operations / DevOps (`docs/operations/`)
| Document | Purpose |
| --- | --- |
| [Deployment Guide](operations/deployment.md) | Production Docker Compose, reverse proxy, frontend static hosting |
| [Monitoring & Logging](operations/monitoring.md) | Serilog CLEF JSON, `X-Correlation-ID`, health probes, slow thresholds |
| [Operations Runbook](operations/runbook.md) | Incident triage for Postgres/Redis, notification delivery, AutoPayout quarantine, VNPay IPN |
| [Backup & Restore](operations/backup-restore.md) | PostgreSQL `pg_dump` / `pg_restore`, migration safety, Cloudflare R2 media |

## 5. User documentation

[User guide](user/user-guide.md) · [FAQ](user/faq.md)
