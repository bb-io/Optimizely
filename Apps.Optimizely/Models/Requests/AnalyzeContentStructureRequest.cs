using Apps.Optimizely.DataSourceHandlers;
using Blackbird.Applications.Sdk.Common;
using Blackbird.Applications.Sdk.Common.Dictionaries;
using Blackbird.Applications.Sdk.Common.Dynamic;

namespace Apps.Optimizely.Models.Requests;

public class AnalyzeContentStructureRequest
{
    [Display("Content IDs", Description = "The root items to analyze. Include provider suffixes for Commerce IDs.")]
    public IEnumerable<string> ContentIds { get; set; } = [];

    [Display("Locale", Description = "Leave empty to use each root's default language.")]
    [DataSource(typeof(LanguageDataSourceHandler))]
    public string? Locale { get; set; }

    [Display("Reference discovery", Description = "Defaults to all content areas. All references also follows individual links and lists, including assets.")]
    [StaticDataSource(typeof(ReferenceDiscoveryDataHandler))]
    public string? ReferenceDiscovery { get; set; }

    [Display("Reference fields", Description = "Paths to follow in Selected fields mode, including any parent fields needed to reach them.")]
    public IEnumerable<string>? ReferenceFields { get; set; }

    [Display("Excluded reference fields", Description = "Paths to skip at every depth, even if selected.")]
    public IEnumerable<string>? ExcludedReferenceFields { get; set; }

    [Display("Excluded providers", Description = "Skip links to providers such as DIGI or CatalogContent.")]
    public IEnumerable<string>? ExcludedProviders { get; set; }

    [Display("Maximum reference depth", Description = "Defaults to 10. Zero inspects only the roots.")]
    public int? MaxDepth { get; set; }

    [Display("Maximum referenced items", Description = "Maximum distinct reference IDs to try per root. Defaults to 500.")]
    public int? MaxReferencedItems { get; set; }

    [Display("Skip unavailable references", Description = "Continue with an incomplete report when an item is missing (404 or 410). Defaults to false.")]
    public bool? SkipUnavailableReferences { get; set; }
}
