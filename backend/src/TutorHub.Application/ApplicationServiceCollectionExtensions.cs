using System.Reflection;
using FileSignatures;
using FluentValidation;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using TutorHub.Application.Common.Behaviors;
using TutorHub.Application.Common.Security;
using TutorHub.Application.Features.Auth;
using TutorHub.Application.Features.Enrollments;
using TutorHub.Application.Features.Reviews;
using TutorHub.Application.Features.Sessions.Scheduling;
using TutorHub.Application.Features.StudentWallets;
using TutorHub.Application.Features.Wallets;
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
        services.AddEnrollmentActivation();
        services.AddSessionScheduling();
        services.AddEnrollmentReviews();
        services.AddWalletWithdrawals();
        services.AddStudentWalletTopUps();
        services.AddOptions<EmailOptions>()
            .BindConfiguration(EmailOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddScoped<TutorHub.Application.Features.Notifications.NotificationWriter>();
        services.AddScoped<TutorHub.Application.Features.Sessions.Payouts.ISessionPayoutService, TutorHub.Application.Features.Sessions.Payouts.SessionPayoutService>();
        services.AddScoped<TutorHub.Application.Features.StudentWallets.Services.IStudentWalletService, TutorHub.Application.Features.StudentWallets.Services.StudentWalletService>();

        return services;
    }
}
