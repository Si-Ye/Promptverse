using Cotabby.Core.Focus;

namespace Cotabby.Core.Tests.Focus;

public sealed class SecureFieldDetectorTests
{
    [Theory]
    [InlineData("短信验证代码")]
    [InlineData("身份验证代码")]
    [InlineData("使用手机收到的六位数登录代码")]
    [InlineData("手机校验代码")]
    [InlineData("一次性登录代码")]
    [InlineData("請輸入簡訊傳送的驗證代碼")]
    [InlineData("ＡＰＩ　Ｋｅｙ")]
    [InlineData("Ｒｅｆｒｅｓｈ＿Ｔｏｋｅｎ")]
    [InlineData("ＯＴＰ")]
    [InlineData("Client secret")]
    [InlineData("API token")]
    [InlineData("Enter the 6-digit code sent by SMS")]
    [InlineData("Enter the code delivered to your phone")]
    public void AuthenticationIntentSurvivesWordingAndWidthVariants(string purpose)
    {
        Assert.True(SecureFieldDetector.IsProtected(purpose, null, null));
        Assert.True(SecureFieldDetector.IsProtected("draft", purpose, ""));
        Assert.True(SecureFieldDetector.IsProtected("draft", "", purpose));
    }

    [Fact]
    public void CombineOnlyTheMetadataOfTheCurrentField()
    {
        Assert.True(SecureFieldDetector.IsProtected("entry", "Code", "We sent an SMS"));
        Assert.True(SecureFieldDetector.IsProtected("refresh", "token", ""));
        Assert.True(SecureFieldDetector.IsProtected("登录", "", "请输入代码"));
        Assert.False(SecureFieldDetector.IsProtected("entry", "Discount code", "Save 10%"));
        Assert.False(SecureFieldDetector.IsProtected("search", "代码搜索", "查找示例"));
        Assert.False(SecureFieldDetector.IsProtected("note", "Tokenization", "Secretary"));
    }

    [Theory]
    [InlineData("TOTP code")]
    [InlineData("HOTP code")]
    [InlineData("MFA code")]
    [InlineData("Enter your 2FA code")]
    [InlineData("Enter the code from your authenticator app")]
    [InlineData("One-time passcode")]
    [InlineData("otpsms")]
    [InlineData("OTPEmail")]
    [InlineData("secondFactorCode")]
    [InlineData("请输入OTP码")]
    [InlineData("动态验证码")]
    [InlineData("动态码")]
    [InlineData("Recovery PIN")]
    [InlineData("T.O.T.P.")]
    [InlineData("验证码（短信）")]
    [InlineData("本机验证器中的代码")]
    public void ASecretPurposeIsProtectedInEveryMetadataSlot(string marker)
    {
        Assert.True(SecureFieldDetector.IsSecretIdentifier(marker));
        Assert.True(SecureFieldDetector.IsSecure(marker, "", "Edit"));
        Assert.True(SecureFieldDetector.IsSecure("", marker, "Edit"));
        Assert.True(SecureFieldDetector.IsSecure("", "", marker));
    }

    [Fact]
    public void AuthenticationMethodsAndDeliveryChannelsComposeInEitherOrder()
    {
        foreach (var method in new[] { "OTP", "TOTP", "HOTP", "MFA", "2FA" })
        foreach (var qualifier in new[] { "SMS", "email", "phone", "code", "authenticator", "verification", "token", "input", "login" })
        foreach (var separator in new[] { "", " ", "_", ".", "-", "\u200B" })
        foreach (var form in new[] { method + separator + qualifier, qualifier + separator + method })
        foreach (var value in new[] { form, form.ToLowerInvariant(), form.ToUpperInvariant() })
        {
            Assert.True(SecureFieldDetector.IsSecretIdentifier(value), value);
            Assert.True(SecureFieldDetector.IsSecure(value), value);
        }
    }

    [Theory]
    [InlineData("hotpink")]
    [InlineData("pinboard")]
    [InlineData("spinningSpeed")]
    [InlineData("Search")]
    [InlineData("Promo code")]
    [InlineData("Please enter the discount code")]
    [InlineData("shippingAddress")]
    [InlineData("hotpot")]
    [InlineData("pinnedTitle")]
    [InlineData("Postal PIN code")]
    public void UnrelatedWordsDoNotBecomeCredentials(string value)
    {
        Assert.False(SecureFieldDetector.IsSecretIdentifier(value));
        Assert.False(SecureFieldDetector.IsSecure(value));
    }

    [Theory]
    [InlineData("api_secret")]
    [InlineData("private_key")]
    [InlineData("recovery_code")]
    [InlineData("authentication_code")]
    [InlineData("settings.API-Secret.TextBox")]
    [InlineData("profile/recoveryCode_2")]
    [InlineData("payment[card_number]")]
    [InlineData("user.passphrase")]
    [InlineData("user\u200bprivate\u200bkey")]
    [InlineData("sécurité_code_de_sécurité")]
    [InlineData("账号_验证码")]
    [InlineData("foo.otp.input")]
    [InlineData("smsOtpCode")]
    [InlineData("smsOTPCode")]
    [InlineData("smsOtpInput")]
    [InlineData("smsOtp")]
    [InlineData("smsotpcode")]
    [InlineData("billingPinCode")]
    [InlineData("paymentPinInput")]
    [InlineData("paymentPINInput")]
    [InlineData("resetPwdInput")]
    [InlineData("loginPIN")]
    [InlineData("accountTotpInput")]
    [InlineData("otpField1")]
    [InlineData("newPwd")]
    [InlineData("form2FAResponse")]
    [InlineData("SMSOTPCode")]
    [InlineData("deviceMFAInput")]
    public void SecretIdentifierCoversLabelsAndCompoundNames(string id)
    {
        Assert.True(SecureFieldDetector.IsSecretIdentifier(id));
        Assert.True(SecureFieldDetector.IsSecretIdentifier(new string('z', 160) + "." + id));
    }

    [Theory]
    [InlineData("shippingAddress")]
    [InlineData("hotpink")]
    [InlineData("hotPink")]
    [InlineData("pinboard")]
    [InlineData("spinningSpeed")]
    [InlineData("promoCode")]
    [InlineData("authorName")]
    [InlineData("tokenizer")]
    [InlineData("API_name")]
    [InlineData("密码学研究")]
    [InlineData("resenha")]
    public void OrdinaryIdentifiersStayAvailable(string id) =>
        Assert.False(SecureFieldDetector.IsSecretIdentifier(id));

    [Fact]
    public void IsSecure_PlainTextField_IsFalse() =>
        Assert.False(SecureFieldDetector.IsSecure("Edit", null, "text field", "Email", null));

    [Fact]
    public void IsSecure_UnrelatedSearchField_IsFalse() =>
        Assert.False(SecureFieldDetector.IsSecure("Edit", null, "text field", "Search", "Type to search"));

    [Fact]
    public void IsSecure_NullAndEmptyMarkers_AreIgnored() =>
        Assert.False(SecureFieldDetector.IsSecure("", null, "", null, ""));

    [Theory]
    [InlineData("secure text field")]
    [InlineData("AXSecureTextField")]
    [InlineData("Password")]
    [InlineData("PASSWORD")]
    public void IsSecure_MatchesAMarkerInsideAnyTextIgnoringCase(string marker) =>
        Assert.True(SecureFieldDetector.IsSecure("Edit", null, marker));

    [Theory]
    [InlineData("secure")]
    [InlineData("password")]
    [InlineData("passcode")]
    [InlineData("passphrase")]
    [InlineData("cvv")]
    [InlineData("cvc")]
    [InlineData("security code")]
    [InlineData("verification code")]
    [InlineData("one-time code")]
    [InlineData("one time code")]
    [InlineData("social security")]
    [InlineData("card number")]
    [InlineData("credit card")]
    public void IsSecure_EverySensitiveMarkerTripsInAnyPosition(string sensitive)
    {
        for (int position = 0; position < 3; position++)
        {
            var markers = new string?[3];
            markers[position] = $"Enter {sensitive} here";

            Assert.True(SecureFieldDetector.IsSecure(markers), $"{sensitive} at {position}");
        }
    }

    [Theory]
    [InlineData("Passwort")]
    [InlineData("Kennwort eingeben")]
    [InlineData("MOT DE PASSE")]
    [InlineData("Contraseña")]
    [InlineData("CONTRASEÑA")]
    [InlineData("Digite sua senha")]
    [InlineData("Wachtwoord")]
    [InlineData("Lösenord")]
    [InlineData("Salasana")]
    [InlineData("Hasło")]
    [InlineData("Введите пароль")]
    [InlineData("ПАРОЛЬ")]
    [InlineData("パスワードを入力")]
    [InlineData("请输入密码")]
    [InlineData("輸入密碼")]
    [InlineData("비밀번호")]
    [InlineData("Numéro de carte")]
    [InlineData("Código de seguridad")]
    public void IsSecure_MatchesLocalizedMarkersIgnoringCase(string marker) =>
        Assert.True(SecureFieldDetector.IsSecure("Edit", null, marker));

    [Theory]
    [InlineData("Suche")]
    [InlineData("Rechercher")]
    [InlineData("Nachricht schreiben")]
    [InlineData("Escribe un comentario")]
    [InlineData("メッセージを入力")]
    [InlineData("搜索")]
    [InlineData("Сообщение")]
    [InlineData("Postal PIN code")]
    // A marker inside another word: a review, to draw, cryptocurrency, encryption, cryptography.
    [InlineData("Escreva sua resenha")]
    [InlineData("Desenhar um diagrama")]
    [InlineData("암호화폐 뉴스")]
    [InlineData("파일 암호화 설정")]
    [InlineData("密码学笔记")]
    [InlineData("密碼學筆記")]
    public void IsSecure_LocalizedEverydayFieldsAreNotSecure(string marker) =>
        Assert.False(SecureFieldDetector.IsSecure("Edit", null, marker));

    [Theory]
    [InlineData("Senha")]
    [InlineData("Confirme as senhas")]
    [InlineData("Nova senha:")]
    [InlineData("(senha)")]
    [InlineData("암호")]
    [InlineData("암호를 입력하세요")]
    [InlineData("새 암호 확인")]
    [InlineData("密码")]
    [InlineData("确认密码")]
    [InlineData("Passwortbestätigung")]
    [InlineData("Anmeldepasswort")]
    [InlineData("Engångslösenord")]
    [InlineData("Podaj hasło")]
    [InlineData("Zadejte heslo")]
    [InlineData("Şifrenizi girin")]
    public void IsSecure_LocalizedMarkersAtAWordOrCompoundStillMatch(string marker) =>
        Assert.True(SecureFieldDetector.IsSecure("Edit", null, marker));
}
