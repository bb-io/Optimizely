using Blackbird.Applications.Sdk.Common.Dictionaries;
using Blackbird.Applications.Sdk.Common.Dynamic;

namespace Apps.Optimizely.DataSourceHandlers;

public class ReferenceDiscoveryDataHandler : IStaticDataSourceItemHandler
{
    public const string ContentAreas = "ContentAreas";
    public const string Selected = "Selected";
    public const string All = "All";

    public IEnumerable<DataSourceItem> GetData() =>
    [
        new(ContentAreas, "All content areas"),
        new(Selected, "Selected fields"),
        new(All, "All references")
    ];
}
