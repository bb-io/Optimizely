using Apps.Optimizely.DataSourceHandlers;
using Blackbird.Applications.Sdk.Common;
using Blackbird.Applications.Sdk.Common.Dynamic;

namespace Apps.Optimizely.Models.Requests;

public class GetContentOriginalJsonRequest : ContentRequest
{
    [DataSource(typeof(LanguageDataSourceHandler))]
    public string? Locale { get; set; }

    [Display("Reference fields")]
    [DataSource(typeof(ReferenceFieldDataHandler))]
    public IEnumerable<string>? ReferenceFields { get; set; }
}
