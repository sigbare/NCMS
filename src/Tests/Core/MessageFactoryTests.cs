using NCMS.Core.Models.Chat;
using NCMS.Core.Tools;

namespace NCMS.Tests.Core;

public class MessageFactoryTests
{
    [Fact]
    public void FromText_WrapsTextInSingleTextPart()
    {
        var parts = MessageFactory.FromText("hello");

        var part = Assert.Single(parts);
        Assert.Equal("hello", Assert.IsType<ChatTextPart>(part).Text);
    }

    [Fact]
    public void FromText_NullText_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => MessageFactory.FromText(null!));
    }

    [Fact]
    public void FromImage_AddsTextAndImageParts()
    {
        var image = new byte[] { 1, 2, 3 };

        var parts = MessageFactory.FromImage("look", "image/png", image);

        Assert.Equal(2, parts.Count);
        Assert.Equal("look", Assert.IsType<ChatTextPart>(parts[0]).Text);
        var imagePart = Assert.IsType<ChatImagePart>(parts[1]);
        Assert.Equal("image/png", imagePart.ContentType);
        Assert.Equal(image, imagePart.Data);
    }

    [Fact]
    public void FromImage_CopiesImageData()
    {
        var source = new byte[] { 1, 2, 3 };
        var parts = MessageFactory.FromImage("look", "image/png", source);

        source[0] = 99;

        Assert.Equal([1, 2, 3], Assert.IsType<ChatImagePart>(parts[1]).Data);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void FromImage_InvalidText_Throws(string? text)
    {
        Assert.ThrowsAny<ArgumentException>(
            () => MessageFactory.FromImage(text!, "image/png", new byte[] { 1 }));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public void FromImage_InvalidContentType_Throws(string? contentType)
    {
        Assert.ThrowsAny<ArgumentException>(
            () => MessageFactory.FromImage("look", contentType!, new byte[] { 1 }));
    }

    [Fact]
    public void FromImage_EmptyImageData_Throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => MessageFactory.FromImage("look", "image/png", []));
    }

    [Fact]
    public void FromImageOnly_AddsOnlyImagePart()
    {
        var parts = MessageFactory.FromImageOnly("image/jpeg", new byte[] { 4, 5 });

        var part = Assert.IsType<ChatImagePart>(Assert.Single(parts));
        Assert.Equal("image/jpeg", part.ContentType);
        Assert.Equal([4, 5], part.Data);
    }

    [Fact]
    public void FromImages_NullImages_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => MessageFactory.FromImages("text", null!));
    }

    [Fact]
    public void FromImages_WithoutImages_ReturnsTextPart()
    {
        var parts = MessageFactory.FromImages("hello", []);

        Assert.Equal("hello", Assert.IsType<ChatTextPart>(Assert.Single(parts)).Text);
    }

    [Fact]
    public void FromImages_AddsTextPromptsAndImages_InOrder()
    {
        var images = new List<ImageAttachment>
        {
            new(new ImageData("image/png", [1]), Prompt: "first image"),
            new(new ImageData("image/png", [2])),
        };

        var parts = MessageFactory.FromImages("hello", images);

        Assert.Equal(4, parts.Count);
        Assert.Equal("hello", Assert.IsType<ChatTextPart>(parts[0]).Text);
        Assert.Equal("first image", Assert.IsType<ChatTextPart>(parts[1]).Text);
        Assert.Equal([1], Assert.IsType<ChatImagePart>(parts[2]).Data);
        Assert.Equal([2], Assert.IsType<ChatImagePart>(parts[3]).Data);
    }

    [Fact]
    public void FromImages_WhitespaceText_DoesNotAddTextPart()
    {
        var images = new List<ImageAttachment>
        {
            new(new ImageData("image/png", [1])),
        };

        var parts = MessageFactory.FromImages("   ", images);

        Assert.Equal("image/png", Assert.IsType<ChatImagePart>(Assert.Single(parts)).ContentType);
    }

    [Fact]
    public void FromImages_NullAttachment_Throws()
    {
        var images = new List<ImageAttachment> { null! };

        Assert.Throws<ArgumentNullException>(() => MessageFactory.FromImages("hello", images));
    }

    [Fact]
    public void FromImages_AttachmentWithoutImage_Throws()
    {
        var images = new List<ImageAttachment> { new(null!) };

        Assert.Throws<ArgumentNullException>(() => MessageFactory.FromImages("hello", images));
    }
}
