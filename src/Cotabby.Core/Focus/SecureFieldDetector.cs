using System.Text;

namespace Cotabby.Core.Focus;

/// <summary>
/// Flags fields whose markers name a secret. The marker set is deliberately broad.
/// A false positive only costs a suggestion while a false negative could show a secret as ghost text.
/// </summary>
public static class SecureFieldDetector
{
    /// <summary>A marker and where in a text it counts.</summary>
    /// <param name="AtWordStart">Only where a word starts, for a word that also sits inside unrelated words.</param>
    /// <param name="NotBefore">Characters that, right after the marker, make it part of another word.</param>
    private readonly record struct Marker(string Text, bool AtWordStart = false, string NotBefore = "")
    {
        public static implicit operator Marker(string text) => new(text);
    }

    private static Marker WordStart(string text) => new(text, AtWordStart: true);

    private static readonly Marker[] SensitiveMarkers =
    [
        "secure", "password", "passcode", "passphrase", "cvv", "cvc", "security code",
        "verification code", "one-time code", "one time code", "social security",
        "sms code", "backup code", "auth code", "two factor code", "second factor code",
        "two step verification", "two factor authentication", "multi factor authentication",
        "authenticator", "authentication app", "login code", "login token", "verification token",
        "two step authentication", "second factor", "verification number",
        "code sent to your", "code we sent", "one use code", "two step code",
        "one time pin", "one time token", "one time pass", "auth token", "authorization code",
        "confirmation code", "sign in code", "recovery key", "security token", "access code",
        "card number", "credit card", "authentication code", "one-time password",
        "api key", "api secret", "private key", "access token", "secret key", "recovery code",
        // The same words in the languages Windows is most used in. A label or placeholder is in the
        // app's language, so an English-only list missed most localized sign-in forms.
        // Short acronyms need word boundaries and are handled separately below.
        // Words of languages that build compounds, such as "Anmeldepasswort", count anywhere, as
        // the English ones do. The others count only where a word starts, since Portuguese "senha"
        // is inside "resenha" (a review) and "desenhar" (to draw). An ending may follow, as in
        // "senhas" or Turkish "şifrenizi".
        // German
        "passwort", "kennwort", "sicherheitscode", "kartennummer", "kartenprüfnummer",
        // French
        WordStart("mot de passe"), WordStart("code de sécurité"), WordStart("numéro de carte"), WordStart("cryptogramme"),
        // Spanish
        WordStart("contraseña"), WordStart("contrasena"), WordStart("clave de acceso"), WordStart("código de seguridad"),
        WordStart("número de tarjeta"),
        // Portuguese
        WordStart("senha"), WordStart("código de segurança"), WordStart("número do cartão"),
        // Italian
        WordStart("codice di sicurezza"), WordStart("numero della carta"),
        // Dutch
        "wachtwoord", "beveiligingscode", "kaartnummer",
        // Swedish, Danish, Norwegian, Finnish
        "lösenord", "säkerhetskod", "adgangskode", "kodeord", "passord", "salasana",
        // Polish, Czech, Turkish
        WordStart("hasło"), WordStart("heslo"), WordStart("şifre"),
        // Russian and Ukrainian
        "пароль",
        // Greek
        "κωδικός πρόσβασης",
        // Japanese
        "パスワード", "暗証番号", "セキュリティコード",
        // Chinese, simplified and traditional. Followed by "study" it is cryptography, and by
        // "child" a codon.
        new("密码", NotBefore: "学學子"), new("密碼", NotBefore: "学學子"), "验证码", "驗證碼",
        "校验码", "校驗碼", "动态口令", "令牌密钥", "访问令牌", "恢复码", "私钥", "API 密钥", "API密钥",
        "动态码", "動態碼", "动态令牌", "动态密码", "動態口令", "短信码", "簡訊碼", "验证器", "驗證器",
        "安全码", "安全碼", "认证码", "認證碼", "一次性口令", "登录码", "登入碼", "备用码", "備用碼",
        "授权码", "授權碼", "确认码", "確認碼", "復原碼", "一次性代码", "双重认证", "两步验证",
        // Korean. Followed by 화 it is encryption or cryptocurrency, and by 학 cryptography.
        "비밀번호", new("암호", NotBefore: "화학"), "인증번호",
        // Arabic, Hebrew, Hindi, Vietnamese, Indonesian, Thai
        "كلمة المرور", "كلمة السر", "סיסמה", "पासवर्ड", WordStart("mật khẩu"), WordStart("kata sandi"), "รหัสผ่าน",
    ];

    // Match the same vocabulary before reading a field with no human-readable label.
    // DOM and native IDs routinely join words or add separators, prefixes and indices.
    private static readonly Marker[] IdentifierMarkers = SensitiveMarkers
        .Select(marker => marker with { Text = Compact(marker.Text) })
        .Where(marker => marker.Text.Length > 0).Distinct().ToArray();

    private static string Compact(string value) => new(value.Where(char.IsLetterOrDigit).ToArray());

    // Match an authentication purpose and a requested proof independently of
    // order, filler words, delivery channel and field position. A bare "code",
    // "number" or "token" in ordinary prose is not sufficient.
    private static readonly string[] VerificationPurposes =
    [
        "验证", "驗證", "校验", "校驗", "认证", "認證", "登录", "登入", "登錄", "短信", "簡訊",
        "一次性", "动态口令", "動態口令", "授权", "授權", "口令", "双因素", "雙因素",
        "authentication", "verification", "verifyyour", "verifyby", "onetime", "oneuse", "signin",
        "login", "logon", "twofactor", "twofold", "twostep", "multifactor", "authorization",
        "sms", "viatext", "textmessage", "senttoyour", "sentby", "sentvia", "wesent", "sentto",
        "receivedby", "receivedon", "inyourinbox", "fromyourphone", "byemail", "viaemail",
        "sentbytext", "textedto", "emailedto", "deliveredto", "verifymobile", "passcode", "identitycheck",
        "動態", "动态", "短訊", "通行", "发送至", "發送至", "发送到", "發送到", "收到的", "安全校验",
        "texted", "confirmyour", "validateyour", "oneoff", "twostep", "2step", "2factor",
    ];

    private static readonly string[] VerificationProofs =
    [
        "code", "digit", "passkey", "securitykey", "token", "碼", "码", "位数", "位數", "口令", "令牌", "数字", "數字",
    ];

    private static readonly string[] CredentialPurposes =
    [
        "api", "client", "refresh", "oauth", "bearer", "access", "identity", "private", "session",
        "application", "personal", "authentication", "serviceaccount", "security", "signing", "developer",
        "integration", "webhook", "authorization", "authenticate", "credential", "auth", "account", "login", "user",
        "应用", "應用", "访问", "存取", "客户", "客戶", "客户端", "用戶端", "刷新", "私有", "私密",
    ];

    private static readonly string[] CredentialProofs =
        ["secret", "token", "apikey", "clientkey", "accesskey", "密钥", "密鑰", "金鑰", "令牌", "權杖"];

    private static bool Mentions(string value, string[] terms)
    {
        foreach (string term in terms)
            if (value.Contains(term, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    [Flags]
    private enum Purpose { None = 0, Verify = 1, Code = 2, Service = 4, Secret = 8 }

    // Providers may split a prompt between the name, help and identifier.
    // Keep only category bits across the checks for this one field.
    private static bool NamesSensitivePurpose(string key, ref Purpose purpose)
    {
        if (Mentions(key, VerificationProofs)) purpose |= Purpose.Code;
        if (Mentions(key, VerificationPurposes)) purpose |= Purpose.Verify;
        if (Mentions(key, CredentialProofs)) purpose |= Purpose.Secret;
        if (Mentions(key, CredentialPurposes)) purpose |= Purpose.Service;
        const Purpose verification = Purpose.Code | Purpose.Verify;
        const Purpose credential = Purpose.Service | Purpose.Secret;
        return (purpose & verification) == verification || (purpose & credential) == credential;
    }

    internal static bool PostalPin(string label, int at)
    {
        int end = at;
        while (end > 0 && !char.IsLetterOrDigit(label[end - 1])) end--;
        return label.AsSpan(0, end).EndsWith("postal", StringComparison.OrdinalIgnoreCase);
    }

    private static readonly string[] ShortSecrets = ["otp", "totp", "hotp", "pin", "pwd", "mfa", "2fa"];
    // Flattened identifiers can put the channel or purpose on either side of
    // the method. Treat both orders equally, including all-uppercase names.
    private static readonly string[] SecretQualifiers =
    [
        "sms", "phone", "mobile", "email", "mail", "text", "voice", "app", "authenticator", "token",
        "user", "account", "reset", "login", "signin", "payment", "billing", "auth", "confirm",
        "current", "new", "old", "code", "input", "field", "number", "box", "value", "response",
        "verification", "verify", "security", "bank", "device", "challenge", "twofactor", "factor", "tel",
        "authentication", "byemail", "bysms", "viaemail", "viasms", "passcode", "passwordless", "key",
        "pass", "secret", "backup", "recovery", "password", "entry", "send", "enter", .. ShortSecrets,
    ];

    private static bool Boundary(string id, int at) =>
        at == 0 || at == id.Length || !char.IsAsciiLetter(id[at - 1]) || !char.IsAsciiLetter(id[at])
        || char.IsUpper(id[at]) && (char.IsLower(id[at - 1]) || at + 1 < id.Length && char.IsLower(id[at + 1]));

    // Split smsOtpCode and smsOTPCode at both kinds of case boundary. For flat
    // identifiers require a known adjacent component instead of matching a
    // substring like "pin" in shippingAddress or "otp" in hotpink.
    private static bool HasShortSecret(string id)
    {
        foreach (string token in ShortSecrets)
        {
            for (int at = id.IndexOf(token, StringComparison.OrdinalIgnoreCase); at >= 0;
                 at = id.IndexOf(token, at + 1, StringComparison.OrdinalIgnoreCase))
            {
                int end = at + token.Length;
                if (token == "pin" && PostalPin(id, at))
                    continue;
                bool left = Boundary(id, at);
                bool right = Boundary(id, end);
                if (left && right) return true;
                foreach (string qualifier in SecretQualifiers)
                {
                    left |= id.AsSpan(0, at).EndsWith(qualifier, StringComparison.OrdinalIgnoreCase);
                    right |= id.AsSpan(end).StartsWith(qualifier, StringComparison.OrdinalIgnoreCase);
                    if (left && right) return true;
                }
            }
        }
        return false;
    }

    /// <summary>Use the provider's metadata even if a snapshot missed its secure flag.</summary>
    public static bool IsProtected(FocusedField field) => field.IsSecure
        || IsProtected(field.AutomationId, field.Label, field.HelpText);

    public static bool IsProtected(string? id, string? name, string? help, string? role = null)
    {
        var purpose = Purpose.None;
        return HasSensitiveMarker(id, ref purpose) || HasSensitiveMarker(name, ref purpose)
            || HasSensitiveMarker(help, ref purpose) || HasSensitiveMarker(role, ref purpose);
    }

    public static bool IsSecretIdentifier(string? id) => IsProtected(id, null, null);

    private static bool HasSensitiveMarker(string? id, ref Purpose purpose)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;
        // Fold compatibility forms (including full-width acronyms) in provider
        // metadata only. Never normalize, save or log the editor's actual text.
        if (!id.All(char.IsAscii))
        {
            try { id = id.Normalize(NormalizationForm.FormKC); }
            catch (ArgumentException) { return true; }
        }
        if (HasShortSecret(id)) return true;
        string key = id.All(char.IsLetterOrDigit) ? id : Compact(id);
        if (!ReferenceEquals(key, id) && HasShortSecret(key)) return true;
        if (NamesSensitivePurpose(key, ref purpose)) return true;
        foreach (var marker in IdentifierMarkers)
        {
            if (!marker.AtWordStart)
            {
                if (Holds(key, marker)) return true;
                continue;
            }
            // Preserve word boundaries for markers such as "senha" in "resenha".
            if (!key.Contains(marker.Text, StringComparison.OrdinalIgnoreCase)) continue;
            for (int at = 0; at < id.Length; at++)
            {
                if (!char.IsLetterOrDigit(id[at]) || at > 0 && char.IsLetterOrDigit(id[at - 1])
                    && !(char.IsLower(id[at - 1]) && char.IsUpper(id[at]))) continue;
                int matched = 0;
                for (int i = at; i < id.Length && matched < marker.Text.Length; i++)
                {
                    if (!char.IsLetterOrDigit(id[i])) continue;
                    if (char.ToUpperInvariant(id[i]) != char.ToUpperInvariant(marker.Text[matched])) break;
                    matched++;
                }
                if (matched == marker.Text.Length) return true;
            }
        }
        return false;
    }

    public static bool IsSecure(params string?[] markers)
    {
        var purpose = Purpose.None;
        foreach (var marker in markers)
        {
            if (HasSensitiveMarker(marker, ref purpose)) return true;
        }
        return false;
    }

    /// <summary>True when <paramref name="sensitive"/> is in <paramref name="text"/>, ignoring case, where it counts.</summary>
    private static bool Holds(string text, Marker sensitive)
    {
        for (int at = text.IndexOf(sensitive.Text, StringComparison.OrdinalIgnoreCase); at >= 0;
             at = text.IndexOf(sensitive.Text, at + 1, StringComparison.OrdinalIgnoreCase))
        {
            if (sensitive.AtWordStart && at > 0 && char.IsLetterOrDigit(text[at - 1])) continue;
            int end = at + sensitive.Text.Length;
            if (end < text.Length && sensitive.NotBefore.Contains(text[end])) continue;
            return true;
        }
        return false;
    }
}
