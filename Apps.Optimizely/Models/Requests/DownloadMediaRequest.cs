using Apps.Optimizely.DataSourceHandlers;
using Blackbird.Applications.Sdk.Common;
using Blackbird.Applications.Sdk.Common.Dynamic;

namespace Apps.Optimizely.Models.Requests;

public class DownloadMediaRequest
{
    [Display("Media ID")]
    [DataSource(typeof(ContentDataSourceHandler))]
    public string ContentId { get; set; } = string.Empty;

    [DataSource(typeof(LanguageDataSourceHandler))]
    public string? Locale { get; set; }
}
