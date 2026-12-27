using Apps.Optimizely.DataSourceHandlers;
using Blackbird.Applications.Sdk.Common;
using Blackbird.Applications.Sdk.Common.Dynamic;
using Blackbird.Applications.Sdk.Common.Files;

namespace Apps.Optimizely.Models.Requests;

public class UploadMediaRequest
{
    [Display("File")]
    public FileReference File { get; set; } = default!;

    [Display("Media ID", Description = "Existing media content ID or GUID to overwrite. Takes precedence over Parent folder ID when set.")]
    [DataSource(typeof(ContentDataSourceHandler))]
    public string? MediaId { get; set; }

    [Display("Parent folder ID", Description = "Parent folder content ID or GUID under which to create a new media item when Media ID is empty.")]
    [DataSource(typeof(ContentDataSourceHandler))]
    public string? ParentId { get; set; }

    [Display("Name", Description = "Optional CMS media name. Defaults to the uploaded file name.")]
    public string? Name { get; set; }

    [Display("CMS content type", Description = "Optional Optimizely media content type (e.g. GenericMedia or ImageFile).")]
    public string? ContentType { get; set; }

    [DataSource(typeof(LanguageDataSourceHandler))]
    public string? Locale { get; set; }

    [Display("Status", Description = "Optional content status (e.g. CheckedOut or Published).")]
    public string? Status { get; set; }
}
