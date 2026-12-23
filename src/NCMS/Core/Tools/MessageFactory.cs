using NCMS.Core.Models.Chat;

namespace NCMS.Core.Tools;

public static class MessageFactory
{
    public static List<ChatContentPart> FromText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return [new ChatTextPart(text)];
    }

    public static List<ChatContentPart> FromImage(
        string text,
        string contentType,
        ReadOnlySpan<byte> imageData)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        return CreateImageContent(text, contentType, imageData);
    }

    public static List<ChatContentPart> FromImageOnly(
        string contentType,
        ReadOnlySpan<byte> imageData) 
            => CreateImageContent(null, contentType, imageData);

    public static List<ChatContentPart> FromImages(
        string text,
        IReadOnlyList<ImageAttachment> images)
    {
        ArgumentNullException.ThrowIfNull(images);

        if (images.Count == 0)
            return FromText(text);

        var parts = new List<ChatContentPart>(1 + images.Count * 2);
        
        if (!string.IsNullOrWhiteSpace(text))
            parts.Add(new ChatTextPart(text));

        foreach (var attachment in images)
        {
            ArgumentNullException.ThrowIfNull(attachment);
            ArgumentNullException.ThrowIfNull(attachment.Image);

            if (!string.IsNullOrWhiteSpace(attachment.Prompt))
                parts.Add(new ChatTextPart(attachment.Prompt));

            parts.Add(new ChatImagePart(attachment.Image.ContentType, attachment.Image.Data));
        }

        return parts;
    }

    private static List<ChatContentPart> CreateImageContent(
        string? text,
        string contentType,
        ReadOnlySpan<byte> imageData)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(contentType);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(imageData.Length);

        var parts = new List<ChatContentPart>(2);

        if (!string.IsNullOrWhiteSpace(text))
            parts.Add(new ChatTextPart(text));

        parts.Add(new ChatImagePart(contentType, imageData.ToArray()));

        return parts;
    }
}

public sealed record ImageData(string ContentType, byte[] Data);
public sealed record ImageAttachment(
    ImageData Image,
    string? Prompt = null);