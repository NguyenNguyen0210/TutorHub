using System.Reflection;
using FileSignatures;
using FluentValidation;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using TutorHub.Application.Common.Behaviors;
using TutorHub.Application.Common.Security;
using TutorHub.Application.Features.Auth;
using TutorHub.Application.Features.Enrollments.Common;
using TutorHub.Application.Features.Notifications;
using TutorHub.Application.Features.Reviews;
using TutorHub.Application.Features.Sessions.Payouts;
using TutorHub.Application.Features.Sessions.Scheduling;
using TutorHub.Application.Features.StudentWallets;
using TutorHub.Application.Features.StudentWallets.Services;
using TutorHub.Application.Options;

namespace TutorHub.Application;

public static class ApplicationServiceCollectionExtensions
{
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        var assembly = Assembly.GetExecutingAssembly();

        services.AddMediatR(cfg =>
        {
            cfg.RegisterServicesFromAssembly(assembly);
            cfg.AddOpenBehavior(typeof(LoggingBehavior<,>));
            cfg.AddOpenBehavior(typeof(ValidationBehavior<,>));
        });

        services.AddValidatorsFromAssembly(assembly);
        services.AddSingleton<IFileFormatInspector>(_ => FileSignatureValidator.CreateInspector());

        services.AddAuthUseCases();
        services.AddEnrollmentReviews();
        services.AddStudentWalletTopUps();

        AddValidatedOptions<PlatformFeeOptions>(services, PlatformFeeOptions.SectionName);
        AddValidatedOptions<SchedulingOptions>(services, SchedulingOptions.SectionName);
        AddValidatedOptions<WithdrawalOptions>(services, WithdrawalOptions.SectionName);
        AddValidatedOptions<EmailOptions>(services, EmailOptions.SectionName);

        services.AddTransient<SessionSchedulePolicy>();
        services.AddScoped<IEnrollmentActivationService, EnrollmentActivationService>();
        services.AddScoped<IEnrollmentCancellationService, EnrollmentCancellationService>();
        services.AddScoped<NotificationService>();
        services.AddScoped<ISessionPayoutService, SessionPayoutService>();
        services.AddScoped<IStudentWalletService, StudentWalletService>();

        return services;
    }

    private static void AddValidatedOptions<TOptions>(IServiceCollection services, string sectionName)
        where TOptions : class
    {
        services.AddOptions<TOptions>()
            .BindConfiguration(sectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();
    }
}
