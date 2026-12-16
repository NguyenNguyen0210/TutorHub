using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using TutorHub.Application.Options;

namespace TutorHub.Application.Features.StudentWallets;

internal static class StudentWalletTopUpsServiceCollectionExtensions
{
    internal static void AddStudentWalletTopUps(this IServiceCollection services)
    {
        services.AddOptions<BankTransferOptions>()
            .BindConfiguration(BankTransferOptions.SectionName)
            .Configure<IConfiguration>((options, config) =>
            {
                var name = config["BankTransfer:BankName"] ?? config["PlatformBankName"];
                if (!string.IsNullOrWhiteSpace(name)) options.BankName = name;

                var accNo = config["BankTransfer:AccountNumber"] ?? config["PlatformBankAccountNo"];
                if (!string.IsNullOrWhiteSpace(accNo)) options.AccountNumber = accNo;

                var accName = config["BankTransfer:AccountName"] ?? config["PlatformBankAccountName"];
                if (!string.IsNullOrWhiteSpace(accName)) options.AccountName = accName;
            })
            .ValidateDataAnnotations()
            .ValidateOnStart();
    }
}
