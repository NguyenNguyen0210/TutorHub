using FluentAssertions;
using Moq;
using TutorHub.Application.Abstractions.Auditing;
using TutorHub.Application.Abstractions.Authentication;
using TutorHub.Application.Abstractions.Caching;
using TutorHub.Application.Abstractions.Email;
using TutorHub.Application.Abstractions.Idempotency;
using TutorHub.Application.Abstractions.Payments;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Abstractions.Realtime;
using TutorHub.Application.Abstractions.Storage;
using TutorHub.Application.Abstractions.Time;
using TutorHub.Application.Features.StudentWallets.Services;
using TutorHub.Application.Features.Services.DTOs;
using TutorHub.Application.Features.Services.GetPublicServices;
using TutorHub.Application.Features.Services.GetServiceDetail;
using TutorHub.Application.Features.Tutors.GetAdminTutors;
using TutorHub.Application.Features.Tutors.GetMyProfile;
using TutorHub.Application.Features.Tutors.GetTutors;
using TutorHub.Application.Features.Users.GetAdminUserById;
using TutorHub.Application.Features.Wishlist.DTOs;
using TutorHub.Application.Features.Wishlist.GetWishlistItems;
using TutorHub.Application.UnitTests.TestHelpers;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;

namespace TutorHub.Application.UnitTests.Features.Services;

public class PublicRatingRegressionTests
{
    private static (IAppDbContext db, Service service) Fixture(bool withReviews)
    {
        var application = new TutorApplication();
        application.Approve(Guid.NewGuid());
        var tutor = new TutorProfile
        {
            Id = Guid.NewGuid(), UserId = Guid.NewGuid(),
            User = new User { FullName = "Tutor", Status = AccountStatus.Active, TutorApplications = new List<TutorApplication> { application } }
        };
        var category = new Category { Id = Guid.NewGuid(), Name = "Math" };
        var subject = new Subject { Id = Guid.NewGuid(), Name = "Math", CategoryId = category.Id, Category = category };
        var service = new Service
        {
            Id = Guid.NewGuid(), TutorProfileId = tutor.Id, TutorProfile = tutor, SubjectId = subject.Id,
            Subject = subject, Title = "Math package", Description = "Course", Price = 1000000,
            TotalSessions = 10
        }.WithStatus(ServiceStatus.Published);
        tutor.Services.Add(service);
        var reviews = new List<Review>();
        if (withReviews)
        {
            Review Row(int rating, Guid serviceId)
            {
                var enrollment = new Enrollment { Id = Guid.NewGuid(), TutorProfileId = tutor.Id, ServiceId = serviceId,
                    StudentProfile = new StudentProfile { User = new User { FullName = "Student" } } };
                var review = Review.Create(enrollment.Id, rating, "Feedback");
                review.Enrollment = enrollment;
                return review;
            }
            reviews.Add(Row(5, service.Id));
            reviews.Add(Row(3, Guid.NewGuid())); // Another package, same tutor.
            var removed = Row(1, service.Id);
            removed.RemoveByAdmin("Moderated", Guid.NewGuid());
            reviews.Add(removed);
        }
        var db = new Mock<IAppDbContext>();
        db.Setup(x => x.Reviews).Returns(MockDbSetHelper.CreateMockDbSet(reviews).Object);
        db.Setup(x => x.Services).Returns(MockDbSetHelper.CreateMockDbSet(new List<Service> { service }).Object);
        db.Setup(x => x.TutorProfiles).Returns(MockDbSetHelper.CreateMockDbSet(new List<TutorProfile> { tutor }).Object);
        db.Setup(x => x.Enrollments).Returns(MockDbSetHelper.CreateMockDbSet(new List<Enrollment>()).Object);
        return (db.Object, service);
    }

    [Theory]
    [InlineData(false, 0, 0, 0, 0)]
    [InlineData(true, 4, 2, 5, 1)]
    public async Task PublicPages_UseVisibleReviewsRatherThanStaleTutorCounters(bool withReviews, int tutorAverage, int tutorCount, int packageAverage, int packageCount)
    {
        var (db, service) = Fixture(withReviews);
        var detail = await new GetServiceDetailQueryHandler(db).Handle(new GetServiceDetailQuery(service.Id), default);
        var listing = await new GetPublicServicesQueryHandler(db).Handle(new GetPublicServicesQuery(), default);
        var tutors = await new GetTutorsQueryHandler(db).Handle(new GetTutorsQuery(), default);
        detail.Tutor.RatingAvg.Should().Be(tutorAverage);
        detail.Tutor.TotalReviews.Should().Be(tutorCount);
        detail.RatingAvg.Should().Be(packageAverage);
        detail.TotalReviews.Should().Be(packageCount);
        listing.Items.Single().TutorRating.Should().Be(tutorAverage);
        listing.Items.Single().TutorTotalReviews.Should().Be(tutorCount);
        tutors.Items.Single().RatingAvg.Should().Be(tutorAverage);
        tutors.Items.Single().TotalReviews.Should().Be(tutorCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MinimumRating_DoesNotAdmitStaleHighScores(bool withReviews)
    {
        var (db, _) = Fixture(withReviews);
        var packages = await new GetPublicServicesQueryHandler(db).Handle(new GetPublicServicesQuery(MinRating: 4.8m), default);
        var tutors = await new GetTutorsQueryHandler(db).Handle(new GetTutorsQuery(MinRating: 4.8m), default);
        packages.TotalCount.Should().Be(0);
        tutors.TotalCount.Should().Be(0);
    }

    [Fact]
    public async Task CachedPackage_DoesNotKeepAnObsoleteTutorRatingAfterReviewsDisappear()
    {
        var (db, service) = Fixture(false);
        var detail = await new GetServiceDetailQueryHandler(db).Handle(new GetServiceDetailQuery(service.Id), default);
        var stale = detail with { Tutor = detail.Tutor with { RatingAvg = 4.9m, TotalReviews = 99 } };
        var cache = new Mock<IServiceDetailCacheService>();
        cache.Setup(x => x.GetServiceDetailAsync(service.Id, It.IsAny<Func<CancellationToken, Task<ServiceDetailDto>>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(stale);
        var result = await new GetServiceDetailQueryHandler(db, cache.Object).Handle(new GetServiceDetailQuery(service.Id), default);
        result.Tutor.RatingAvg.Should().Be(0);
        result.Tutor.TotalReviews.Should().Be(0);
    }

    [Fact]
    public async Task PriceCeiling_RemainsInclusiveAsAdvertisedByTheUpdatedLabel()
    {
        var (db, _) = Fixture(false);
        var packages = await new GetPublicServicesQueryHandler(db).Handle(new GetPublicServicesQuery(MaxPrice: 1000000), default);
        packages.Items.Single().Price.Should().Be(1000000);
        var below = await new GetPublicServicesQueryHandler(db).Handle(new GetPublicServicesQuery(MaxPrice: 999999), default);
        below.TotalCount.Should().Be(0);
    }

    [Fact]
    public async Task AllRatingReaders_UseConsistentFilterAndTwoDecimalRounding()
    {
        var application = new TutorApplication();
        application.Approve(Guid.NewGuid());
        var tutorUser = new User
        {
            Id = Guid.NewGuid(),
            Email = "tutor@example.com",
            FullName = "Tutor",
            Role = UserRole.Tutor,
            Status = AccountStatus.Active,
            TutorApplications = new List<TutorApplication> { application }
        };
        var tutor = new TutorProfile
        {
            Id = Guid.NewGuid(),
            UserId = tutorUser.Id,
            User = tutorUser
        };
        var studentUser = new User { Id = Guid.NewGuid(), FullName = "Student", Role = UserRole.Student };
        var studentProfile = new StudentProfile { Id = Guid.NewGuid(), UserId = studentUser.Id, User = studentUser };

        var category = new Category { Id = Guid.NewGuid(), Name = "Math" };
        var subject = new Subject { Id = Guid.NewGuid(), Name = "Algebra", CategoryId = category.Id, Category = category };
        var service = new Service
        {
            Id = Guid.NewGuid(),
            TutorProfileId = tutor.Id,
            TutorProfile = tutor,
            SubjectId = subject.Id,
            Subject = subject,
            Title = "Algebra Mastery",
            Description = "Course",
            Price = 500_000,
            TotalSessions = 5
        }.WithStatus(ServiceStatus.Published);
        tutor.Services.Add(service);

        Review MakeReview(int rating, bool removed = false)
        {
            var enrollment = new Enrollment
            {
                Id = Guid.NewGuid(),
                TutorProfileId = tutor.Id,
                ServiceId = service.Id,
                StudentProfile = studentProfile
            };
            var review = Review.Create(enrollment.Id, rating, "Note");
            review.Enrollment = enrollment;
            if (removed)
            {
                review.RemoveByAdmin("Removed", Guid.NewGuid());
            }
            return review;
        }

        // Visible: 5, 5, 4 -> avg = 14 / 3 = 4.6666... -> rounded to 4.67; removed 1-star ignored.
        var reviews = new List<Review>
        {
            MakeReview(5),
            MakeReview(5),
            MakeReview(4),
            MakeReview(1, removed: true)
        };
        var wishlist = new List<WishlistItem>
        {
            new()
            {
                Id = Guid.NewGuid(),
                UserId = studentUser.Id,
                ItemType = WishlistItemType.Tutor,
                TutorProfileId = tutor.Id,
                TutorProfile = tutor
            }
        };

        var db = new Mock<IAppDbContext>();
        db.Setup(x => x.Reviews).Returns(MockDbSetHelper.CreateMockDbSet(reviews).Object);
        db.Setup(x => x.Services).Returns(MockDbSetHelper.CreateMockDbSet(new List<Service> { service }).Object);
        db.Setup(x => x.TutorProfiles).Returns(MockDbSetHelper.CreateMockDbSet(new List<TutorProfile> { tutor }).Object);
        db.Setup(x => x.Users).Returns(MockDbSetHelper.CreateMockDbSet(new List<User> { tutorUser }).Object);
        db.Setup(x => x.StudentProfiles).Returns(MockDbSetHelper.CreateMockDbSet(new List<StudentProfile> { studentProfile }).Object);
        db.Setup(x => x.WishlistItems).Returns(MockDbSetHelper.CreateMockDbSet(wishlist).Object);
        db.Setup(x => x.Enrollments).Returns(MockDbSetHelper.CreateMockDbSet(new List<Enrollment>()).Object);
        db.Setup(x => x.Sessions).Returns(MockDbSetHelper.CreateMockDbSet(new List<Session>()).Object);
        db.Setup(x => x.AuditLogs).Returns(MockDbSetHelper.CreateMockDbSet(new List<AuditLog>()).Object);
        db.Setup(x => x.Bookings).Returns(MockDbSetHelper.CreateMockDbSet(new List<Booking>()).Object);
        db.Setup(x => x.TutorApplications).Returns(MockDbSetHelper.CreateMockDbSet(new List<TutorApplication> { application }).Object);

        var detail = await new GetServiceDetailQueryHandler(db.Object).Handle(new GetServiceDetailQuery(service.Id), default);
        var listing = await new GetPublicServicesQueryHandler(db.Object).Handle(new GetPublicServicesQuery(), default);
        var tutors = await new GetTutorsQueryHandler(db.Object).Handle(new GetTutorsQuery(), default);
        var adminTutors = await new GetAdminTutorsQueryHandler(db.Object).Handle(new GetAdminTutorsQuery(), default);
        var adminUser = await new GetAdminUserByIdQueryHandler(db.Object).Handle(new GetAdminUserByIdQuery(tutorUser.Id), default);

        var tutorCurrentUser = new StubCurrentUserService();
        tutorCurrentUser.Set(tutorUser.Id, UserRole.Tutor);
        var myProfile = await new GetMyProfileQueryHandler(db.Object, tutorCurrentUser).Handle(new GetMyProfileQuery(), default);

        var studentCurrentUser = new StubCurrentUserService();
        studentCurrentUser.Set(studentUser.Id, UserRole.Student);
        var wishlistResult = await new GetWishlistItemsQueryHandler(db.Object, studentCurrentUser)
            .Handle(new GetWishlistItemsQuery(WishlistItemType.Tutor), default);
        var wishlistTutor = wishlistResult.Items.Single().Should().BeOfType<WishlistTutorDto>().Subject;

        detail.Tutor.RatingAvg.Should().Be(4.67m);
        detail.Tutor.TotalReviews.Should().Be(3);
        listing.Items.Single().TutorRating.Should().Be(4.67m);
        listing.Items.Single().TutorTotalReviews.Should().Be(3);
        tutors.Items.Single().RatingAvg.Should().Be(4.67m);
        tutors.Items.Single().TotalReviews.Should().Be(3);
        adminTutors.Items.Single().RatingAvg.Should().Be(4.67m);
        adminTutors.Items.Single().TotalReviews.Should().Be(3);
        adminUser.TutorProfile!.RatingAvg.Should().Be(4.67m);
        adminUser.TutorProfile!.TotalReviews.Should().Be(3);
        myProfile.RatingAvg.Should().Be(4.67m);
        myProfile.TotalReviews.Should().Be(3);
        wishlistTutor.RatingAvg.Should().Be(4.67m);
        wishlistTutor.TotalReviews.Should().Be(3);
    }
}
