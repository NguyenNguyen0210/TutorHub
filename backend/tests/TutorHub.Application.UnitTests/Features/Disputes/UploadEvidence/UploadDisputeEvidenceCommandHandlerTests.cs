using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using TutorHub.Application.Abstractions.Persistence;
using TutorHub.Application.Abstractions.Storage;
using TutorHub.Application.Common.Exceptions;
using TutorHub.Application.Common.Files;
using TutorHub.Application.Features.Disputes.UploadDisputeEvidence;
using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;
using Xunit;

namespace TutorHub.Application.UnitTests.Features.Disputes.UploadEvidence;

public class UploadDisputeEvidenceCommandHandlerTests
{
    private static readonly byte[] ValidPng = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D];

    private readonly Mock<IAppDbContext> _contextMock = new();
    private readonly StubCurrentUserService _currentUser = new();
    private readonly UploadDisputeEvidenceCommandHandler _handler;
    private readonly Mock<IObjectStorageService> _storage = new();

    public UploadDisputeEvidenceCommandHandlerTests()
    {
        _handler = new UploadDisputeEvidenceCommandHandler(
            _contextMock.Object,
            StubClock.Instance,
            _currentUser,
            _storage.Object,
            NullLogger<UploadDisputeEvidenceCommandHandler>.Instance);
    }

    [Fact]
    public async Task Handle_ValidParticipant_UploadsEvidenceSuccessfully()
    {
        var studentId = Guid.NewGuid();
        var dispute = new Dispute
        {
            Id = Guid.NewGuid(),
            InitiatorUserId = studentId,
            RespondentUserId = Guid.NewGuid()
        };
        var evidences = new List<DisputeEvidence>();

        _contextMock.Setup(c => c.Disputes).Returns(MockDbSetHelper.CreateMockDbSet(new List<Dispute> { dispute }).Object);
        _contextMock.Setup(c => c.DisputeEvidences).Returns(MockDbSetHelper.CreateMockDbSet(evidences).Object);
        _storage.Setup(x => x.UploadAsync(It.IsAny<Stream>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Stream _, string key, string mime, CancellationToken _) => new StoredFileResult(key, ValidPng.Length, mime, null));

        _currentUser.Set(studentId, UserRole.Student);
        var command = new UploadDisputeEvidenceCommand(dispute.Id, "screenshot.png", new MemoryStream(ValidPng), ValidPng.Length);

        var result = await _handler.Handle(command, CancellationToken.None);

        result.Should().NotBeNull();
        result.FileName.Should().Be("screenshot.png");
        evidences.Should().ContainSingle(e => e.FileName == "screenshot.png");
    }

    [Fact]
    public async Task Handle_NonParticipantNonAdmin_ThrowsForbiddenException()
    {
        var dispute = new Dispute
        {
            Id = Guid.NewGuid(),
            InitiatorUserId = Guid.NewGuid(),
            RespondentUserId = Guid.NewGuid()
        };

        _contextMock.Setup(c => c.Disputes).Returns(MockDbSetHelper.CreateMockDbSet(new List<Dispute> { dispute }).Object);
        _contextMock.Setup(c => c.DisputeEvidences).Returns(MockDbSetHelper.CreateMockDbSet(new List<DisputeEvidence>()).Object);

        _currentUser.Set(Guid.NewGuid(), UserRole.Student);
        var command = new UploadDisputeEvidenceCommand(dispute.Id, "screenshot.png", new MemoryStream(ValidPng), ValidPng.Length);

        await Assert.ThrowsAsync<ForbiddenException>(() => _handler.Handle(command, CancellationToken.None));
        _storage.Verify(x => x.UploadAsync(It.IsAny<Stream>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_WhenSaveChangesThrows_CleansUpUploadedObject()
    {
        var studentId = Guid.NewGuid();
        var dispute = new Dispute { Id = Guid.NewGuid(), InitiatorUserId = studentId, RespondentUserId = Guid.NewGuid() };

        _contextMock.Setup(c => c.Disputes).Returns(MockDbSetHelper.CreateMockDbSet(new List<Dispute> { dispute }).Object);
        _contextMock.Setup(c => c.DisputeEvidences).Returns(MockDbSetHelper.CreateMockDbSet(new List<DisputeEvidence>()).Object);
        _contextMock.Setup(c => c.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("Database write failed"));
        _storage.Setup(x => x.UploadAsync(It.IsAny<Stream>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Stream _, string key, string mime, CancellationToken _) => new StoredFileResult(key, ValidPng.Length, mime, null));

        _currentUser.Set(studentId, UserRole.Student);
        var command = new UploadDisputeEvidenceCommand(dispute.Id, "screenshot.png", new MemoryStream(ValidPng), ValidPng.Length);

        await Assert.ThrowsAsync<InvalidOperationException>(() => _handler.Handle(command, CancellationToken.None));

        _storage.Verify(x => x.DeleteAsync(It.IsAny<string>(), CancellationToken.None), Times.Once);
    }

    [Fact]
    public async Task Handle_WhenDisputeClosedDuringUpload_ThrowsConflictAndCleansUpUploadedObject()
    {
        var studentId = Guid.NewGuid();
        var dispute = new Dispute { Id = Guid.NewGuid(), InitiatorUserId = studentId, RespondentUserId = Guid.NewGuid() };

        _contextMock.Setup(c => c.Disputes).Returns(MockDbSetHelper.CreateMockDbSet(new List<Dispute> { dispute }).Object);
        _contextMock.Setup(c => c.DisputeEvidences).Returns(MockDbSetHelper.CreateMockDbSet(new List<DisputeEvidence>()).Object);
        _storage.Setup(x => x.UploadAsync(It.IsAny<Stream>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback(() => dispute.ResolveByAdmin(Guid.NewGuid(), DisputeResolutionDecision.DismissedNoFinancialChange, "Closed", StubClock.Instance.UtcNow))
            .ReturnsAsync((Stream _, string key, string mime, CancellationToken _) => new StoredFileResult(key, ValidPng.Length, mime, null));

        _currentUser.Set(studentId, UserRole.Student);
        var command = new UploadDisputeEvidenceCommand(dispute.Id, "screenshot.png", new MemoryStream(ValidPng), ValidPng.Length);

        await Assert.ThrowsAsync<ConflictException>(() => _handler.Handle(command, CancellationToken.None));

        _storage.Verify(x => x.DeleteAsync(It.IsAny<string>(), CancellationToken.None), Times.Once);
    }

    [Fact]
    public async Task Handle_WhenUserReachedEvidenceQuota_ThrowsBadRequestWithoutUploading()
    {
        var studentId = Guid.NewGuid();
        var dispute = new Dispute { Id = Guid.NewGuid(), InitiatorUserId = studentId, RespondentUserId = Guid.NewGuid() };
        var existing = Enumerable.Range(0, UploadLimits.MaxEvidenceFilesPerUserPerDispute)
            .Select(i => new DisputeEvidence { Id = Guid.NewGuid(), DisputeId = dispute.Id, UploadedByUserId = studentId, FileName = $"f{i}.png" })
            .ToList();

        _contextMock.Setup(c => c.Disputes).Returns(MockDbSetHelper.CreateMockDbSet(new List<Dispute> { dispute }).Object);
        _contextMock.Setup(c => c.DisputeEvidences).Returns(MockDbSetHelper.CreateMockDbSet(existing).Object);

        _currentUser.Set(studentId, UserRole.Student);
        var command = new UploadDisputeEvidenceCommand(dispute.Id, "sixth.png", new MemoryStream(ValidPng), ValidPng.Length);

        await Assert.ThrowsAsync<BadRequestException>(() => _handler.Handle(command, CancellationToken.None));
        _storage.Verify(x => x.UploadAsync(It.IsAny<Stream>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }
}
