namespace VibeBooks.Core;

public enum MetadataField { Title, Author, Isbn }

public sealed record MetadataMatch(string Title, string Authors, string Isbn = "", string Publisher = "", int? Year = null);

public interface IMetadataSource
{
    string Id { get; }
    string Name { get; }
    Task<IReadOnlyList<MetadataMatch>> SearchAsync(MetadataField field, string query, CancellationToken cancellationToken);
}
