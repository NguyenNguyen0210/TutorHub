using FluentAssertions;
using TutorHub.Application.Features.Services.GetPublicServices;
using TutorHub.Application.Features.Tutors.GetTutors;
using TutorHub.Domain.Entities;

namespace TutorHub.Api.IntegrationTests;

public class MarketplaceSearchTests(IntegrationWebApplicationFactory factory) : IntegrationTestBase(factory)
{
    private Service Offer(TutorProfile tutor, Subject subject, string title, decimal price)
    {
        var service = new Service
        {
            Id = Guid.NewGuid(), TutorProfileId = tutor.Id, SubjectId = subject.Id,
            Title = title, Description = "Test", TotalSessions = 3,
            SessionDurationMinutes = 60, Price = price, CreatedAt = DateTime.UtcNow
        };
        service.Publish();
        Db.Services.Add(service);
        return service;
    }

    [Fact]
    public async Task FiltersAndBothPriceSortsUseTheSamePublishedOffer()
    {
        var (_, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (_, _, expensive) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);
        var (_, other, reviewer) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (_, _, cheap) = await SeedHelper.SeedMarketplaceAsync(Db, other, reviewer.Id);
        Db.TutorSubjects.Add(new TutorSubject
        {
            TutorProfileId = other.Id, SubjectId = expensive.SubjectId, IsActive = true
        });
        await Db.SaveChangesAsync();
        var bySubject = new GetTutorsQuery(SubjectId: expensive.SubjectId);
        (await SendAsync(bySubject)).Items.Single().Id.Should().Be(tutor.Id);

        expensive.Price = 3_000_000;
        Offer(tutor, cheap.Subject, "English", 500_000);
        Offer(other, expensive.Subject, "IELTS", 2_000_000);
        Offer(other, expensive.Subject, "Advanced", 4_000_000);
        await Db.SaveChangesAsync();

        (await SendAsync(new GetTutorsQuery(SubjectId: expensive.SubjectId, MaxPrice: 1_000_000)))
            .Items.Should().BeEmpty();
        (await SendAsync(new GetTutorsQuery(CategoryId: expensive.Subject.CategoryId, MaxPrice: 1_000_000)))
            .Items.Should().BeEmpty();
        var asc = new GetTutorsQuery(SubjectId: expensive.SubjectId, SortBy: "price_asc");
        var page = await SendAsync(asc);
        page.Items.Last().Subjects.Should().BeEquivalentTo(new[] { cheap.Subject.Name, expensive.Subject.Name });
        page.Items.First().Subjects.Should().OnlyHaveUniqueItems();
        page.Items.Select(x => x.MinPrice).Should().Equal(2_000_000m, 3_000_000m);
        (await SendAsync(asc with { SortBy = "price_desc" })).Items.Select(x => x.Id).Should().Equal(tutor.Id, other.Id);
    }

    [Fact]
    public async Task SearchRanksPhrasesKeepsNamesAndNeverCombinesPackages()
    {
        var (user, tutor, admin) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        var (_, _, first) = await SeedHelper.SeedMarketplaceAsync(Db, tutor, admin.Id);
        var (secondUser, second, reviewer) = await SeedHelper.SeedTutorWithWalletAsync(Db);
        await SeedHelper.SeedMarketplaceAsync(Db, second, reviewer.Id);
        var key = Guid.NewGuid().ToString("N")[..10];
        first.Subject.Name = "Toán " + key;
        user.FullName = "Nguyễn Văn An";
        secondUser.FullName = "Nguyễn Toàn " + key;
        first.Title = "Python " + key;
        Offer(tutor, first.Subject, "Python " + key + " cơ bản", 900_000);
        Offer(tutor, first.Subject, "Python nâng cao " + key, 900_000);
        Offer(tutor, first.Subject, "C++ 100%_AI", 900_000);
        await Db.SaveChangesAsync();

        var tutors = await SendAsync(new GetTutorsQuery(Search: "toan " + key));
        tutors.Items.Select(t => t.Id).Should().Equal(tutor.Id, second.Id);
        (await SendAsync(new GetTutorsQuery(Search: "nguyen an", SubjectId: first.SubjectId)))
            .Items.Single().Id.Should().Be(tutor.Id);
        (await SendAsync(new GetTutorsQuery(Search: "python C++", SubjectId: first.SubjectId)))
            .Items.Should().BeEmpty();
        var search = new GetPublicServicesQuery(SubjectId: first.SubjectId, Search: "python " + key);
        (await SendAsync(search)).Items.Select(s => s.Title).Should().Equal(first.Title,
            "Python " + key + " cơ bản", "Python nâng cao " + key);
        (await SendAsync(search with { PageSize = 1, PageNumber = 2 })).Items.Single().Title.Should().EndWith("cơ bản");
        (await SendAsync(search with { Search = "python co ban" })).Items.Should().ContainSingle();
        (await SendAsync(search with { Search = "C++ %_" })).Items.Should().ContainSingle();
        (await SendAsync(search with { Search = "python %" })).Items.Should().BeEmpty();
    }
}
