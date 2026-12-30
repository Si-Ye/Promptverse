using Cotabby.Core.Focus;
using Cotabby.Core.Tests.Suggestions;

namespace Cotabby.Core.Tests.Focus;

public sealed class FieldSafetyTests
{
    [Fact]
    public void NoPermissionFromMissingCriticalFactsOrMalformedMetadata()
    {
        var ordinary = new FieldMetadata("search", "Search", null);
        Assert.Equal(FieldSafetyDecision.Uncertain, FieldSafetyPolicy.BeforeRead(ordinary, true, null));
        Assert.Equal(FieldSafetyDecision.Protected, FieldSafetyPolicy.BeforeRead(ordinary, true, true));
        Assert.Equal(FieldSafetyDecision.Allowed, FieldSafetyPolicy.BeforeRead(ordinary, true, false));
        Assert.Equal(FieldSafetyDecision.Uncertain, FieldSafetyPolicy.BeforeRead(
            new FieldMetadata(null, new string('x', 5000), null), true));
        Assert.Equal(FieldSafetyDecision.Uncertain, FieldSafetyPolicy.BeforeRead(
            new FieldMetadata(null, "\ud800", null), true));
        Assert.Equal(FieldSafetyDecision.Uncertain, FieldSafetyPolicy.Evaluate(Fields.Text("") with { ProcessId = 0 }));
    }

    [Theory]
    [InlineData("draft", "Enter the 6-digit code to verify this device", "")]
    [InlineData("draft", "", "请输入发到手机上的六位代码完成身份核验")]
    [InlineData("draft", "API", "Key")]
    [InlineData("client", "ＫＥＹ", "")]
    [InlineData("newDevice", "確認身分", "輸入收到的六位數字")]
    [InlineData("grant", "Key", "API")]
    [InlineData("entry", "验证身份", "来自手机的信息码")]
    [InlineData("entry", "Six digits", "Confirm your identity")]
    [InlineData("entry", "Sign in", "Your registered email")]
    [InlineData("entry", "Login", "Account")]
    [InlineData("loginEmail", "", "")]
    [InlineData("contact", "绑定手机号", "用于登录")]
    [InlineData("entry", "Bank card", "Expiry date")]
    [InlineData("entry", "卡片有效期", "用于支付")]
    [InlineData("entry", "Recovery", "phrase")]
    [InlineData("entry", "Access", "Token")]
    [InlineData("entry", "One use", "number")]
    public void ClearSignalsMustStopBeforeReading(string id, string name, string help) =>
        Assert.True(SecureFieldDetector.IsProtected(id, name, help));

    [Theory]
    [InlineData("entry", "Ｐｏｓｔａｌ PIN code", "")]
    [InlineData("entry", "Tracking number", "We sent the order")]
    [InlineData("edit", "Code signing certificate search", "")]
    [InlineData("search", "登录页面源代码搜索", "")]
    [InlineData("entry", "Search notes on designing code", "")]
    [InlineData("entry", "API", "Keyboard shortcut")]
    [InlineData("editor", "Search API key documentation", "")]
    [InlineData("entry", "Application tokenization examples", "")]
    [InlineData("entry", "验证码发送失败提示文案", "编辑标题")]
    [InlineData("entry", "Find password reset instructions", "")]
    [InlineData("edit", "动态二维码生成器", "")]
    [InlineData("entry", "Shipping address", "")]
    [InlineData("entry", "Enter the 6-digit postal code", "")]
    public void OrdinaryMetadataRemainsUsable(string id, string name, string help)
    {
        var field = Fields.Text("", singleLine: true) with { AutomationId = id, Label = name, HelpText = help };
        Assert.False(SecureFieldDetector.IsProtected(field));
        Assert.False(CredentialFieldDetector.IsCredentialField(field));
    }
}
