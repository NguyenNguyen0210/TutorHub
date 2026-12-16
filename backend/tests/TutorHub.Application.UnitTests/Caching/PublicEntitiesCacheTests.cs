using System.Collections.Concurrent;
using FluentAssertions;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Features.Services.DTOs;
using TutorHub.Application.Features.Tutors.DTOs;
using TutorHub.Infrastructure.Caching;

namespace TutorHub.Application.UnitTests.Caching;

public class PublicEntitiesCacheTests
{
    private sealed class FakeDistributedCache : IDistributedCache
    {
        public readonly ConcurrentDictionary<string, byte[]> Store = new();

        public byte[]? Get(string key) => Store.TryGetValue(key, out var value) ? value : null;
        public Task<byte[]?> GetAsync(string key, CancellationToken token = default) => Task.FromResult(Get(key));
        public void Refresh(string key) { }
        public Task RefreshAsync(string key, CancellationToken token = default) => Task.CompletedTask;
        public void Remove(string key) => Store.TryRemove(key, out _);
        public Task RemoveAsync(string key, CancellationToken token = default)
        {
            Store.TryRemove(key, out _);
            return Task.CompletedTask;
        }
        public void Set(string key, byte[] value, DistributedCacheEntryOptions options) => Store[key] = value;
        public Task SetAsync(string key, byte[] value, DistributedCacheEntryOptions options, CancellationToken token = default)
        {
            Set(key, value, options);
            return Task.CompletedTask;
        }
    }

    private sealed class ThrowingDistributedCache : IDistributedCache
    {
        private static Exception Outage() => new InvalidOperationException("redis down");
        public byte[]? Get(string key) => throw Outage();
        public Task<byte[]?> GetAsync(string key, CancellationToken token = default) => throw Outage();
        public void Refresh(string key) => throw Outage();
        public Task RefreshAsync(string key, CancellationToken token = default) => throw Outage();
        public void Remove(string key) => throw Outage();
        public Task RemoveAsync(string key, CancellationToken token = default) => throw Outage();
        public void Set(string key, byte[] value, DistributedCacheEntryOptions options) => throw Outage();
        public Task SetAsync(string key, byte[] value, DistributedCacheEntryOptions options, CancellationToken token = default) => throw Outage();
    }

    private sealed class CorruptDistributedCache : IDistributedCache
    {
        private static readonly byte[] Garbage = [0xFF, 0xFE, 0x00, 0x42, 0x99];
        public byte[]? Get(string key) => Garbage;
        public Task<byte[]?> GetAsync(string key, CancellationToken token = default) => Task.FromResult<byte[]?>(Garbage);
        public void Refresh(string key) { }
        public Task RefreshAsync(string key, CancellationToken token = default) => Task.CompletedTask;
        public void Remove(string key) { }
        public Task RemoveAsync(string key, CancellationToken token = default) => Task.CompletedTask;
        public void Set(string key, byte[] value, DistributedCacheEntryOptions options) { }
        public Task SetAsync(string key, byte[] value, DistributedCacheEntryOptions options, CancellationToken token = default) => Task.CompletedTask;
    }

    private static (ServiceProvider Provider, HybridCache HybridCache) BuildHybridCache(IDistributedCache l2)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(l2);
        services.AddHybridCache();
        var provider = services.BuildServiceProvider();
        return (provider, provider.GetRequiredService<HybridCache>());
    }

    [Fact]
    public async Task ServiceDetailCache_SecondCallServedFromCache()
    {
        var (provider, hybrid) = BuildHybridCache(new FakeDistributedCache());
        await using var _ = provider;
        var cacheService = new ServiceDetailCacheService(hybrid, NullLogger<ServiceDetailCacheService>.Instance);
        var serviceId = Guid.NewGuid();
        var factoryInvoked = 0;

        Task<ServiceDetailDto> Factory(CancellationToken ct)
        {
            factoryInvoked++;
            return Task.FromResult(CreateSampleServiceDetail(serviceId));
        }

        var first = await cacheService.GetServiceDetailAsync(serviceId, Factory);
        var second = await cacheService.GetServiceDetailAsync(serviceId, Factory);

        second.Should().BeEquivalentTo(first);
        factoryInvoked.Should().Be(1);
    }

    [Fact]
    public async Task ServiceDetailCache_Invalidate_DropsEntryAndRequeries()
    {
        var (provider, hybrid) = BuildHybridCache(new FakeDistributedCache());
        await using var _ = provider;
        var cacheService = new ServiceDetailCacheService(hybrid, NullLogger<ServiceDetailCacheService>.Instance);
        var serviceId = Guid.NewGuid();
        var factoryInvoked = 0;

        Task<ServiceDetailDto> Factory(CancellationToken ct)
        {
            factoryInvoked++;
            return Task.FromResult(CreateSampleServiceDetail(serviceId));
        }

        await cacheService.GetServiceDetailAsync(serviceId, Factory);
        factoryInvoked.Should().Be(1);

        await cacheService.InvalidateServiceDetailAsync(serviceId);

        await cacheService.GetServiceDetailAsync(serviceId, Factory);
        factoryInvoked.Should().Be(2);
    }

    [Fact]
    public async Task ServiceDetailCache_NotFoundException_IsNotCachedAndPropagates()
    {
        var (provider, hybrid) = BuildHybridCache(new FakeDistributedCache());
        await using var _ = provider;
        var cacheService = new ServiceDetailCacheService(hybrid, NullLogger<ServiceDetailCacheService>.Instance);
        var serviceId = Guid.NewGuid();
        var available = false;
        var factoryInvoked = 0;

        Task<ServiceDetailDto> Factory(CancellationToken ct)
        {
            factoryInvoked++;
            if (!available) throw new NotFoundException("Service", serviceId);
            return Task.FromResult(CreateSampleServiceDetail(serviceId));
        }

        var act = () => cacheService.GetServiceDetailAsync(serviceId, Factory);
        await act.Should().ThrowAsync<NotFoundException>();
        factoryInvoked.Should().Be(1);

        available = true;
        var loaded = await cacheService.GetServiceDetailAsync(serviceId, Factory);
        loaded.Id.Should().Be(serviceId);
        factoryInvoked.Should().Be(2);
    }

    [Fact]
    public async Task ServiceDetailCache_FailOpen_WhenRedisThrows_FallsBackToFactoryAndInvalidationDoesNotThrow()
    {
        var (provider, hybrid) = BuildHybridCache(new ThrowingDistributedCache());
        await using var _ = provider;
        var cacheService = new ServiceDetailCacheService(hybrid, NullLogger<ServiceDetailCacheService>.Instance);
        var serviceId = Guid.NewGuid();

        var result = await cacheService.GetServiceDetailAsync(
            serviceId,
            _ => Task.FromResult(CreateSampleServiceDetail(serviceId)));

        result.Id.Should().Be(serviceId);

        var invalidate = () => cacheService.InvalidateServiceDetailAsync(serviceId);
        await invalidate.Should().NotThrowAsync();
    }

    [Fact]
    public async Task ServiceDetailCache_CorruptL2Payload_FallsBackToFactory()
    {
        var (provider, hybrid) = BuildHybridCache(new CorruptDistributedCache());
        await using var _ = provider;
        var cacheService = new ServiceDetailCacheService(hybrid, NullLogger<ServiceDetailCacheService>.Instance);
        var serviceId = Guid.NewGuid();

        var result = await cacheService.GetServiceDetailAsync(
            serviceId,
            _ => Task.FromResult(CreateSampleServiceDetail(serviceId)));

        result.Id.Should().Be(serviceId);
    }

    [Fact]
    public async Task ServiceDetailCache_ConcurrentColdKeyCallers_CoalesceToSingleFactoryExecution()
    {
        var (provider, hybrid) = BuildHybridCache(new FakeDistributedCache());
        await using var _ = provider;
        var cacheService = new ServiceDetailCacheService(hybrid, NullLogger<ServiceDetailCacheService>.Instance);
        var serviceId = Guid.NewGuid();
        var factoryInvoked = 0;
        var releaseFactory = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var factoryStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        async Task<ServiceDetailDto> SlowFactory(CancellationToken ct)
        {
            Interlocked.Increment(ref factoryInvoked);
            factoryStarted.TrySetResult();
            await releaseFactory.Task.WaitAsync(ct);
            return CreateSampleServiceDetail(serviceId);
        }

        var firstTask = cacheService.GetServiceDetailAsync(serviceId, SlowFactory);
        await factoryStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var waitingTasks = Enumerable.Range(0, 4)
            .Select(_ => cacheService.GetServiceDetailAsync(serviceId, SlowFactory))
            .ToArray();

        releaseFactory.SetResult();
        var results = await Task.WhenAll(waitingTasks.Prepend(firstTask));

        factoryInvoked.Should().Be(1);
        results.Should().AllSatisfy(r => r.Id.Should().Be(serviceId));
    }

    [Fact]
    public async Task ServiceDetailCache_WhenFirstCallerCancels_SecondWaitingCallerStillReceivesValue()
    {
        var (provider, hybrid) = BuildHybridCache(new FakeDistributedCache());
        await using var _ = provider;
        var cacheService = new ServiceDetailCacheService(hybrid, NullLogger<ServiceDetailCacheService>.Instance);
        var serviceId = Guid.NewGuid();
        var factoryStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFactory = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var factoryTokenWasCanceled = false;

        async Task<ServiceDetailDto> Factory(CancellationToken ct)
        {
            factoryStarted.TrySetResult();
            try
            {
                await releaseFactory.Task.WaitAsync(ct);
            }
            catch (OperationCanceledException)
            {
                factoryTokenWasCanceled = true;
                throw;
            }
            return CreateSampleServiceDetail(serviceId);
        }

        using var caller1Cts = new CancellationTokenSource();
        var caller1Task = cacheService.GetServiceDetailAsync(serviceId, Factory, caller1Cts.Token);
        await factoryStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var caller2Task = cacheService.GetServiceDetailAsync(serviceId, Factory, CancellationToken.None);

        // Give caller 2 a moment to join the shared HybridCache stampede entry before caller 1 cancels.
        await Task.Delay(50);
        caller1Cts.Cancel();

        var caller1Act = async () => await caller1Task;
        await caller1Act.Should().ThrowAsync<OperationCanceledException>();

        releaseFactory.SetResult();
        var caller2Result = await caller2Task;

        factoryTokenWasCanceled.Should().BeFalse();
        caller2Result.Id.Should().Be(serviceId);
    }

    [Fact]
    public async Task TutorProfileCache_SecondCallServedFromCache_AndInvalidateDropsEntry()
    {
        var (provider, hybrid) = BuildHybridCache(new FakeDistributedCache());
        await using var _ = provider;
        var cacheService = new TutorProfileCacheService(hybrid, NullLogger<TutorProfileCacheService>.Instance);
        var tutorId = Guid.NewGuid();
        var factoryInvoked = 0;

        Task<TutorProfileDto> Factory(CancellationToken ct)
        {
            factoryInvoked++;
            return Task.FromResult(CreateSampleTutorProfile(tutorId));
        }

        var first = await cacheService.GetTutorProfileAsync(tutorId, Factory);
        var second = await cacheService.GetTutorProfileAsync(tutorId, Factory);

        second.Should().BeEquivalentTo(first);
        factoryInvoked.Should().Be(1);

        await cacheService.InvalidateTutorProfileAsync(tutorId);

        await cacheService.GetTutorProfileAsync(tutorId, Factory);
        factoryInvoked.Should().Be(2);
    }

    private static ServiceDetailDto CreateSampleServiceDetail(Guid serviceId) => new(
        Id: serviceId,
        Title: "Master .NET 8",
        Description: "Clean Architecture course",
        CoverImageUrl: null,
        TrialLessonUrl: null,
        TrialVideoUrl: null,
        LearningScope: null,
        ExpectedOutcome: null,
        TargetAudience: new List<string>(),
        Prerequisites: new List<string>(),
        TotalSessions: 10,
        SessionDurationMinutes: 90,
        Price: 3000000m,
        PricePerSession: 300000m,
        Status: "Published",
        CreatedAt: DateTime.UtcNow,
        Subject: new ServiceSubjectDto(Guid.NewGuid(), "Backend", Guid.NewGuid(), "IT"),
        Tutor: new ServiceTutorSnapshotDto(
            Guid.NewGuid(), Guid.NewGuid(), "Nguyen Van A", null, "Senior Dev", "Computer Science",
            5, 4.9m, 20, 50, true),
        Curriculum: new List<CurriculumItemDto>(),
        Faqs: new List<FaqItemDto>(),
        Metrics: new ServiceMetricsDto(10, 5, 98.0),
        RecentReviews: new List<ServiceReviewItemDto>());

    private static TutorProfileDto CreateSampleTutorProfile(Guid tutorProfileId) => new(
        Id: tutorProfileId,
        UserId: Guid.NewGuid(),
        FullName: "Tran Thi B",
        AvatarUrl: null,
        Bio: "Experienced Tutor",
        Education: "Pedagogy",
        ExperienceYears: 4,
        RatingAvg: 4.8m,
        TotalReviews: 15,
        Subjects: new List<TutorSubjectDto>(),
        Services: new List<ServiceSummaryDto>());
}
