using Microsoft.EntityFrameworkCore;

namespace TutorHub.Application.Common.Exceptions;

public static class DbUpdateExceptionExtensions
{
    public const string CategoriesActiveNameIndex = "UX_Categories_ActiveName";
    public const string SubjectsActiveNameIndex = "UX_Subjects_ActiveName";
    public const string ReviewsEnrollmentIdIndex = "IX_Reviews_EnrollmentId";
    public const string ReportsBookingReporterIndex = "IX_Reports_BookingId_ReporterUserId";
    public const string TutorApplicationsActivePerUserIndex = "UX_TutorApplications_OneActivePerUser";
    public const string TutorProfilesUserIdIndex = "IX_TutorProfiles_UserId";
    public const string WalletsUserIdIndex = "IX_Wallets_UserId";
    public const string UsersEmailIndex = "IX_Users_Email";
    public const string UsersNormalizedEmailIndex = "UX_Users_NormalizedEmail";
    public const string ExternalLoginsProviderUserIndex = "IX_ExternalLogins_Provider_ProviderUserId";
    public const string WishlistItemsUserTutorIndex = "IX_wishlist_items_UserId_TutorProfileId";
    public const string WishlistItemsUserServiceIndex = "IX_wishlist_items_UserId_ServiceId";
    public const string MediaObjectKeyIndex = "IX_Media_ObjectKey";
    public const string StudentProfilesUserIdIndex = "IX_StudentProfiles_UserId";
    public const string EnrollmentsBookingIdIndex = "IX_Enrollments_BookingId";
    public const string LearningRecordsSessionIdIndex = "IX_LearningRecords_SessionId";
    public const string DisputesActiveSessionIdIndex = "IX_Disputes_ActiveSessionId";
    public const string DisputesFinancialResolutionSessionIdIndex = "IX_Disputes_FinancialResolutionSessionId";
    public const string DisputeResponsesPrimaryKey = "PK_DisputeResponses";
    public const string NotificationsDedupIndex = "IX_Notifications_Dedup";
    public const string ConversationsParticipantsIndex = "IX_Conversations_Participants";

    public static bool IsUniqueViolation(this DbUpdateException ex, params string[] constraintNames)
    {
        var inner = ex.InnerException;
        if (inner == null)
        {
            return false;
        }

        var sqlState = inner.GetType().GetProperty("SqlState")?.GetValue(inner) as string;
        var constraint = inner.GetType().GetProperty("ConstraintName")?.GetValue(inner) as string;
        var message = inner.Message;

        var isUnique = sqlState == "23505"
            || message.Contains("23505", StringComparison.OrdinalIgnoreCase);
        if (!isUnique)
        {
            return false;
        }

        if (constraintNames.Length == 0)
        {
            return true;
        }

        return constraintNames.Any(name =>
            string.Equals(constraint, name, StringComparison.OrdinalIgnoreCase)
            || message.Contains(name, StringComparison.OrdinalIgnoreCase));
    }
}
