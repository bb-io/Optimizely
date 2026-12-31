using Apps.Optimizely.DataSourceHandlers;
using Blackbird.Applications.Sdk.Common;
using Blackbird.Applications.Sdk.Common.Dynamic;

namespace Apps.Optimizely.Models.Requests;

public class GetContentImagesRequest : ContentRequest
{
    [DataSource(typeof(LanguageDataSourceHandler))]
    public string? Locale { get; set; }

    [Display("Reference fields", Description = "Content areas to follow at each level. Leave empty for all content areas. Image fields on each item are always checked.")]
    [DataSource(typeof(ReferenceFieldDataHandler))]
    public IEnumerable<string>? ReferenceFields { get; set; }

    [Display("Maximum reference depth", Description = "Defaults to 10. Use zero to check only the selected content item.")]
    public int? MaxDepth { get; set; }
}
