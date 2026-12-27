using JobFunnel.Catalog.Domain.Taxonomy;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Bson.Serialization.Serializers;

namespace JobFunnel.Catalog.Infrastructure.Persistence;

/// <summary>
/// Reads a posting's term either as it is stored now or as a bare string, as postings were stored
/// before the Taxonomy: such a term is a pending Spelling, <see cref="RequirementLevel.Mentioned"/>.
/// The index creation rewrites them once; reading both keeps a posting readable meanwhile, such as
/// one a pod of the previous version writes during a rollout.
/// </summary>
internal sealed class PostingTermDocumentSerializer : SerializerBase<PostingTermDocument>, IBsonDocumentSerializer
{
    private static readonly Lazy<IBsonSerializer<PostingTermDocument>> Stored = new(() =>
    {
        var map = new BsonClassMap<PostingTermDocument>();
        map.AutoMap();
        map.Freeze();
        return new BsonClassMapSerializer<PostingTermDocument>(map);
    });

    public override PostingTermDocument Deserialize(BsonDeserializationContext context, BsonDeserializationArgs args)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Reader.GetCurrentBsonType() == BsonType.String)
        {
            return Legacy(context.Reader.ReadString());
        }

        return Stored.Value.Deserialize(context, args);
    }

    public override void Serialize(BsonSerializationContext context, BsonSerializationArgs args, PostingTermDocument value) =>
        Stored.Value.Serialize(context, args, value);

    // Lets queries name the term's fields, as they would without this serializer.
    public bool TryGetMemberSerializationInfo(string memberName, out BsonSerializationInfo serializationInfo) =>
        ((IBsonDocumentSerializer)Stored.Value).TryGetMemberSerializationInfo(memberName, out serializationInfo);

    internal static PostingTermDocument Legacy(string spelling) => new()
    {
        Spelling = spelling,
        Key = Spelling.KeyOf(spelling),
        Level = RequirementLevel.Mentioned,
        TermId = null,
        Name = spelling,
    };
}
