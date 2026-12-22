using Cotabby.Core.Focus;
using Cotabby.Win32.Focus;

namespace Cotabby.Inference.Tests;

public sealed class NativeEditTests
{
    [Theory]
    [InlineData(0, false)]
    [InlineData(0x40000000, true)]
    [InlineData(0x40000800, false)]
    [InlineData(0x40000020, false)]
    public void NativeStyleMustBeKnownWritableAndUnmasked(int style, bool allowed) =>
        Assert.Equal(allowed, NativeEdit.WritableStyle(style));

    [Fact]
    public void NativeRangeRetainsTailAndSelectionAndNeverSplitsTheCaretPair()
    {
        var reading = NativeEdit.Slice("a🌱中文", 3, 3);
        Assert.Equal(("a🌱中文", 3, false), reading!.Value);
        Assert.Equal(("a中文", 1, true), NativeEdit.Slice("a🌱中文", 1, 3)!.Value);
        Assert.Null(NativeEdit.Slice("a🌱中文", 2, 2));
        Assert.Null(NativeEdit.Slice("x", 3, 4));
        Assert.Null(NativeEdit.Slice("xy", 2, 1));
        Assert.Null(NativeEdit.Slice(new string('x', 16385), 1, 1));
        Assert.Equal(511, NativeEdit.Slice(new string('z', 511) + "🌱", 0, 0)!.Value.Text.Length);
    }

    [Theory]
    [InlineData("one-time-code", true)]
    [InlineData("api_key", true)]
    [InlineData("account.password", true)]
    [InlineData("newPasscode", true)]
    [InlineData("AccessToken", true)]
    [InlineData("search", false)]
    [InlineData("shippingAddress", false)]
    [InlineData("tokenizer", false)]
    public void SecretIdsAreRecognizedEvenWhenTheLabelIsMissing(string name, bool blocked) =>
        Assert.Equal(blocked, SecureFieldDetector.IsSecretIdentifier(name));
}
