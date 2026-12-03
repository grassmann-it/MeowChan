namespace MeowChan;

public sealed partial class Registry
{
    // Resolve only the declared routes. No catalog, source or worker request is made.
    internal (ResourceId Id, string Url, string SourceName)? LookupDownloadLink(string url)
    {
        if (Resolve(url, out Resource? resource) != AdmissionStatus.Added || resource == null) return null;
        var provider = resource.Thread?.Board.ImageBoard ?? resource.Board!.ImageBoard;
        return (new ResourceId(resource.Key.Source, resource.Key.Board, resource.Key.Thread), resource.Url, provider.NiceName);
    }
}
