using TutorHub.Domain.Entities;
using TutorHub.Domain.Enums;

namespace TutorHub.Domain.UnitTests.Common.Builders;

public class TutorProfileBuilder
{
    private Guid _id = Guid.NewGuid();
    private User? _user;
    private Guid? _userId;
    private string _bio = "Experienced educator with 5+ years of teaching experience.";
    private int _experienceYears = 5;
    private string _education = "B.Sc. in Mathematics Education";

    public TutorProfileBuilder WithId(Guid id)
    {
        _id = id;
        return this;
    }

    public TutorProfileBuilder WithUser(User user)
    {
        _user = user;
        _userId = user.Id;
        return this;
    }

    public TutorProfileBuilder WithUserId(Guid userId)
    {
        _userId = userId;
        return this;
    }

    public TutorProfileBuilder WithBio(string bio)
    {
        _bio = bio;
        return this;
    }

    public TutorProfile Build()
    {
        var user = _user ?? new UserBuilder()
            .WithId(_userId ?? Guid.NewGuid())
            .WithRole(UserRole.Tutor)
            .WithFullName("Default Tutor")
            .Build();

        var profile = new TutorProfile
        {
            Id = _id,
            UserId = user.Id,
            User = user,
            Bio = _bio,
            ExperienceYears = _experienceYears,
            Education = _education,
            TutorSubjects = new List<TutorSubject>()
        };

        return profile;
    }
}
