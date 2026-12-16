using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;

namespace TutorHub.Domain.UnitTests.Common.Builders;

public class BookingBuilder
{
    private static readonly DateTime DefaultCreatedAt = new(2030, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private Guid _id = Guid.NewGuid();
    private StudentProfile? _studentProfile;
    private TutorProfile? _tutorProfile;
    private Subject? _subject;
    private BookingStatus _status = BookingStatus.Paid;
    private DateTime? _holdingExpiresAt;
    private DateTime? _confirmedAt;
    private DateTime? _completedAt;
    private DateTime? _cancelledAt;
    private CancelledBy? _cancelledBy;
    private string? _cancellationReason;
    private readonly List<Transaction> _transactions = new();

    private Guid _serviceId = Guid.NewGuid();
    private Service? _service;
    private decimal _totalPrice = 200_000m;
    private int _totalSessions = 1;
    private int _sessionDurationMinutes = 60;
    private Enrollment? _enrollment;

    public BookingBuilder WithId(Guid id)
    {
        _id = id;
        return this;
    }

    public BookingBuilder WithService(Service service)
    {
        _service = service;
        _serviceId = service.Id;
        _totalPrice = service.Price;
        _totalSessions = service.TotalSessions;
        _sessionDurationMinutes = service.SessionDurationMinutes;
        return this;
    }

    public BookingBuilder WithServiceId(Guid serviceId)
    {
        _serviceId = serviceId;
        return this;
    }

    public BookingBuilder WithSnapshot(decimal totalPrice, int totalSessions = 1, int sessionDurationMinutes = 60)
    {
        _totalPrice = totalPrice;
        _totalSessions = totalSessions;
        _sessionDurationMinutes = sessionDurationMinutes;
        return this;
    }

    public BookingBuilder WithEnrollment(Enrollment enrollment)
    {
        _enrollment = enrollment;
        return this;
    }

    public BookingBuilder WithStudent(StudentProfile studentProfile)
    {
        _studentProfile = studentProfile;
        return this;
    }

    public BookingBuilder WithTutor(TutorProfile tutorProfile)
    {
        _tutorProfile = tutorProfile;
        return this;
    }

    public BookingBuilder WithSubject(Subject subject)
    {
        _subject = subject;
        return this;
    }

    public BookingBuilder WithStatus(BookingStatus status)
    {
        _status = status;
        return this;
    }

    public BookingBuilder WithHoldingExpiresAt(DateTime? expiresAt)
    {
        _holdingExpiresAt = expiresAt;
        return this;
    }

    public BookingBuilder WithConfirmedAt(DateTime? confirmedAt)
    {
        _confirmedAt = confirmedAt;
        return this;
    }

    public BookingBuilder WithCompletedAt(DateTime? completedAt)
    {
        _completedAt = completedAt;
        return this;
    }

    public BookingBuilder WithCancellation(CancelledBy actor, string reason, DateTime? cancelledAt = null)
    {
        _status = BookingStatus.Cancelled;
        _cancelledBy = actor;
        _cancellationReason = reason;
        _cancelledAt = cancelledAt ?? new DateTime(2030, 1, 9, 12, 0, 0, DateTimeKind.Utc);
        return this;
    }

    public BookingBuilder WithTransaction(Transaction? transaction)
    {
        if (transaction != null)
        {
            _transactions.Add(transaction);
        }

        return this;
    }

    public Booking Build()
    {
        var student = _studentProfile ?? new StudentProfileBuilder().Build();
        var tutor = _tutorProfile ?? new TutorProfileBuilder().Build();
        var subject = _subject ?? new SubjectBuilder().Build();
        var service = _service ?? CreatePublishedService(tutor, subject);
        service.Id = _serviceId;

        var booking = new Booking
        {
            Id = _id,
            StudentProfileId = student.Id,
            StudentProfile = student,
            TutorProfileId = tutor.Id,
            TutorProfile = tutor,
            SubjectId = subject.Id,
            Subject = subject,
            HoldingExpiresAt = _holdingExpiresAt,
            ConfirmedAt = _confirmedAt,
            CompletedAt = _completedAt,
            CancelledAt = _cancelledAt,
            CancelledBy = _cancelledBy,
            CancellationReason = _cancellationReason,
            CreatedAt = DefaultCreatedAt,
            ServiceId = _serviceId,
            Service = service,
            TotalPrice = _totalPrice,
            TotalSessions = _totalSessions,
            SessionDurationMinutes = _sessionDurationMinutes,
            Enrollment = _enrollment,
            Transactions = _transactions,
            Reports = new List<Report>()
        };

        switch (_status)
        {
            case BookingStatus.Holding:
                break;
            case BookingStatus.Paid:
                booking.MarkPaid(_confirmedAt ?? DefaultCreatedAt);
                if (_holdingExpiresAt.HasValue) booking.HoldingExpiresAt = _holdingExpiresAt;
                if (_confirmedAt == null) booking.ConfirmedAt = null;
                break;
            case BookingStatus.Expired:
                booking.Expire(_cancelledAt ?? DefaultCreatedAt);
                if (_cancelledBy.HasValue) booking.CancelledBy = _cancelledBy;
                if (_cancellationReason != null) booking.CancellationReason = _cancellationReason;
                break;
            case BookingStatus.Cancelled:
                booking.Cancel(_cancelledBy == CancelledBy.Tutor ? CancelledBy.System : (_cancelledBy ?? CancelledBy.Student), _cancellationReason, _cancelledAt ?? DefaultCreatedAt);
                if (_cancelledBy.HasValue) booking.CancelledBy = _cancelledBy;
                break;
        }

        return booking;
    }

    private Service CreatePublishedService(TutorProfile tutor, Subject subject)
    {
        var service = new Service
        {
            Id = _serviceId,
            TutorProfileId = tutor.Id,
            TutorProfile = tutor,
            SubjectId = subject.Id,
            Subject = subject,
            Title = "Test Service",
            Description = "Test Service Description",
            TotalSessions = _totalSessions,
            SessionDurationMinutes = _sessionDurationMinutes,
            Price = _totalPrice
        };
        service.Publish();
        return service;
    }
}
