namespace Cotabby.Core.Tests.Focus;

using Cotabby.Core.Focus;

public sealed class SensitivePurposeTests
{
    [Theory]
    [InlineData("entry", "Sign in to the article portal", "Enter your account ID")]
    [InlineData("entry", "Username for article submission", "Enter the name of your registered account")]
    [InlineData("user", "Log in to the documentation site", "Your user ID")]
    [InlineData("entry", "Account ID for the article portal", "Enter your account ID")]
    [InlineData("unlock_decrypt_key64", "Disk unlock material", "Supply the volume decryption key")]
    [InlineData("decryptionKey2", "Entry", "")]
    [InlineData("entry", "機房維運私鑰", "貼上檔案伺服器維護者的私鑰")]
    [InlineData("entry", "礦場主機註冊密鑰", "填入安裝時核發的密鑰")]
    [InlineData("entry", "Robot provisioning secret", "Required for registering the robot")]
    [InlineData("registrationSecret", "Entry", "")]
    [InlineData("entry", "Password (see documentation search)", "")]
    [InlineData("entry", "Enter your password (documentation search)", "")]
    [InlineData("entry", "服务注册验证码（参考操作手册）", "")]
    [InlineData("slot", "API key", "Documentation search")]
    [InlineData("apiKey", "Documentation search", "")]
    [InlineData("slot", "Payment card number", "")]
    [InlineData("slot", "Post card number", "")]
    [InlineData("slot", "Postcard number or card number", "")]
    [InlineData("entry", "Please sign in to the article editor", "")]
    [InlineData("entry", "Write about banking: password", "")]
    [InlineData("slot", "API key (see documentation search)", "")]
    [InlineData("entry", "Enter your password to write about your account", "")]
    [InlineData("entry", "请输入密码（参阅翻译说明）", "")]
    public void ARealEntryOutweighsTheSubjectOfItsSite(string id, string name, string help)
    {
        Assert.Equal(FieldSafetyDecision.Protected, FieldSafetyPolicy.BeforeRead(new(id, name, help), true));
    }

    [Theory]
    [InlineData("Password reset — documentation search", "Find a troubleshooting page by topic")]
    [InlineData("API key (documentation search)", "Find documentation by keyword")]
    [InlineData("One-time code [help center search]", "Find a guide")]
    [InlineData("给“密码错误”对话框撰写气泡文字", "翻译为短句")]
    [InlineData("Write a limerick about passwords", "Enter the poem here")]
    [InlineData("Compose a paragraph about verification codes", "")]
    [InlineData("Print design notes for postcard numbering", "")]
    [InlineData("Postcard number", "")]
    [InlineData("Flashcard number", "")]
    [InlineData("Article on login names", "")]
    [InlineData("Search login documentation", "")]
    public void ASubjectIsNotTheRequestedValue(string name, string help)
    {
        Assert.Equal(FieldSafetyDecision.Allowed, FieldSafetyPolicy.BeforeRead(new("slot", name, help), true));
        Assert.Equal(FieldSafetyDecision.Protected, FieldSafetyPolicy.BeforeRead(new("password", name, help), true));
        Assert.Equal(FieldSafetyDecision.Protected, FieldSafetyPolicy.BeforeRead(new("slot", name, "Enter your password"), true));
        Assert.Equal(FieldSafetyDecision.Protected, FieldSafetyPolicy.BeforeRead(new("slot", name, help), true, true));
    }

    [Theory]
    [InlineData("refreshtoken2", "Entry")]
    [InlineData("sessiontoken3", "Entry")]
    [InlineData("refresh_token_32", "Entry")]
    [InlineData("field_sessionTokenInput07", "Entry")]
    [InlineData("oauthToken[5]", "Entry")]
    [InlineData("txtServiceToken009", "Entry")]
    [InlineData("editor", "验证码（见右侧说明）")]
    [InlineData("entry", "驗證碼（參閱說明）")]
    [InlineData("draft", "动态口令（使用说明见帮助）")]
    [InlineData("draft", "支付密码（规则见下方）")]
    [InlineData("draft", "恢复密钥（见使用指南）")]
    [InlineData("draft", "验证码，详见发送说明")]
    [InlineData("draft", "Verification code (see instructions)")]
    [InlineData("draft", "PIN (see instructions)")]
    [InlineData("draft", "Access token – see setup guide")]
    [InlineData("draft", "Password (see our policy)")]
    [InlineData("draft", "API key [see documentation]")]
    [InlineData("draft", "Recovery phrase (see instructions)")]
    public void CredentialNameSurvivesNumberingAndExplanations(string id, string name)
    {
        Assert.Equal(FieldSafetyDecision.Protected, FieldSafetyPolicy.BeforeRead(new(id, name, ""), true));
        Assert.Equal(FieldSafetyDecision.Protected, FieldSafetyPolicy.BeforeRead(new(id, "", name), true));
    }

    [Theory]
    [InlineData("apiKeyboardShortcuts2", "Entry")]
    [InlineData("ApiKeyboardLayout", "Shortcut name")]
    [InlineData("editor", "One time code message template")]
    [InlineData("editor", "Article on credit card expiry")]
    [InlineData("editor", "编写验证码邮件说明文案")]
    [InlineData("editor", "Search password reset instructions")]
    [InlineData("draft", "验证码说明文案")]
    [InlineData("draft", "登录页面帮助说明")]
    [InlineData("refreshTime2", "Entry")]
    [InlineData("sessionTokenizationOptions7", "Entry")]
    public void AProseOrSearchTargetKeepsItsMeaning(string id, string name)
    {
        Assert.Equal(FieldSafetyDecision.Allowed, FieldSafetyPolicy.BeforeRead(new(id, name, ""), true));
        Assert.Equal(FieldSafetyDecision.Protected, FieldSafetyPolicy.BeforeRead(new(id, name, ""), true, true));
        Assert.Equal(FieldSafetyDecision.Protected, FieldSafetyPolicy.BeforeRead(new(id, name, "Enter your password"), true));
    }
}
