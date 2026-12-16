# ADR-0002: Vertical Slice Architecture

- **Status:** Accepted
- **Context:** Organizing `TutorHub.Application` by technical layers or user roles (`Admin/`, `Tutors/`) scattered related use cases across multiple top-level directories.
- **Decision:** Organize `TutorHub.Application/Features/` by **business capability** (`Auth`, `Bookings`, `Categories`, `Conversations`, `Disputes`, `Enrollments`, `LearningRecords`, `Media`, `Notifications`, `Payments`, `PlatformSettings`, `Reports`, `Reviews`, `Services`, `Sessions`, `StudentWallets`, `Subjects`, `Transactions`, `TutorApplications`, `Tutors`, `Users`, `Wallets`, `Wishlist`, `Administration`) with each use case owning its Command/Query, Handler, Validator, and slice-local DTOs.
- **Consequences:**
  - High cohesion: all user, tutor, and admin use cases for a capability live together.
  - Reduced cross-feature coupling while preserving role-based authorization at the API/handler level.
