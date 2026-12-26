namespace TutorHub.Application.Features.Categories;

public static class CatalogCacheKeys
{
    public const string PublicCategories = "catalog:public:categories";
    public const string PublicSubjects = "catalog:public:subjects";
    public static readonly string[] All = [PublicCategories, PublicSubjects];
    public static readonly TimeSpan Ttl = TimeSpan.FromMinutes(15);
}
