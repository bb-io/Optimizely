using Blackbird.Applications.Sdk.Common;
using Blackbird.Applications.Sdk.Common.Files;

namespace Apps.Optimizely.Models.Responses;

public class AnalyzeContentStructureOutput
{
    [Display("Discovery report", Description = "JSON inventory with field counts, source items, links, limits and reasons for skips.")]
    public FileReference DiscoveryReport { get; set; } = default!;

    [Display("Localizable fields", Description = "Candidate text paths, including empty fields. Check the report before translation.")]
    public string[] LocalizableFields { get; set; } = [];

    [Display("Populated localizable fields", Description = "Candidate text paths with a nonempty value on at least one analyzed item.")]
    public string[] PopulatedLocalizableFields { get; set; } = [];

    [Display("Fields to review", Description = "String paths that may contain settings, identifiers or other technical values.")]
    public string[] FieldsToReview { get; set; } = [];

    [Display("Reference fields", Description = "All detected reference paths, including empty and excluded fields.")]
    public string[] ReferenceFields { get; set; } = [];

    [Display("Followed reference fields", Description = "Only paths with at least one resolved link in this scan.")]
    public string[] FollowedReferenceFields { get; set; } = [];

    [Display("Discovery complete", Description = "All requested roots and in-scope links were covered in the requested language without truncation.")]
    public bool DiscoveryComplete { get; set; }

    [Display("Roots requested")]
    public int RootsRequested { get; set; }

    [Display("Roots analyzed")]
    public int RootsAnalyzed { get; set; }

    [Display("Incomplete root IDs")]
    public string[] IncompleteRootIds { get; set; } = [];

    [Display("Unavailable root IDs", Description = "Requested items that returned no content.")]
    public string[] UnavailableRootIds { get; set; } = [];

    [Display("Referenced items downloaded", Description = "Distinct resolved reference items by ID and language across all roots.")]
    public int ReferencedItemsDownloaded { get; set; }

    [Display("Depth limit reached")]
    public bool DepthLimitReached { get; set; }

    [Display("Item limit reached")]
    public bool ItemLimitReached { get; set; }

    [Display("Excluded links", Description = "Links intentionally outside the selected scope. These do not make discovery incomplete.")]
    public int ExcludedLinks { get; set; }

    [Display("Skipped references", Description = "In-scope links that could not be followed, with the root, parent, target and reason.")]
    public DiscoverySkip[] SkippedReferences { get; set; } = [];

    [Display("Warnings")]
    public string[] Warnings { get; set; } = [];
}

public record DiscoverySkip(
    [property: Display("Root content ID")] string RootId,
    [property: Display("Parent content ID")] string ParentId,
    [property: Display("Reference field")] string Field,
    [property: Display("Target content ID")] string? TargetId,
    [property: Display("Reason")] string Reason);
