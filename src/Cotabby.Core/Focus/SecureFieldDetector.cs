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
        "client secret", "recovery phrase", "seed phrase", "bank account number", "card expiry", "card expiration",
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
        "校验码", "校驗碼", "动态口令", "令牌密钥", "访问令牌", "恢复码", "私钥", "私鑰", "API 密钥", "API密钥", "接口密钥", "登录口令", "登入密碼", "助记词", "助記詞", "支付口令", "银行卡号", "銀行卡號",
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

    public static bool IsProtected(string? id, string? name, string? help, string? role = null) =>
        FieldSafetyPolicy.BeforeRead(new(id, name, help, role), entry: false) != FieldSafetyDecision.Allowed;

    internal static bool ContainsSecret(FieldMetadata metadata)
    {
        var purpose = new FieldPurpose();
        return HasSensitiveMarker(metadata.Id, ref purpose)
            || HasSensitiveMarker(metadata.Name, ref purpose, description: true)
            || HasSensitiveMarker(metadata.Help, ref purpose, description: true)
            || HasSensitiveMarker(metadata.Role, ref purpose)
            || purpose.Sensitive;
    }

    public static bool IsSecretIdentifier(string? id) => IsProtected(id, null, null);

    private static bool HasSensitiveMarker(string? id, ref FieldPurpose purpose, bool description = false)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;
        if (description && FieldPurpose.IsWritingTask(id)) return false;
        string key = id.All(char.IsLetterOrDigit) ? id : Compact(id);
        if (!purpose.Add(id, key))
        {
            // "Code (see instructions)" still asks for a code. Only a reference
            // in the same slot may be set aside, never another field's evidence.
            int end = id.AsSpan().IndexOfAny("([【,，;；—–:：".AsSpan());
            if (end < 0) end = id.IndexOf(" - ", StringComparison.Ordinal);
            if (end < 0) end = id.IndexOf(" see ", StringComparison.OrdinalIgnoreCase);
            if (end < 0) end = id.IndexOf(" refer to ", StringComparison.OrdinalIgnoreCase);
            if (end <= 0) return false;
            // A search label qualifies the whole field. "See documentation"
            // is just a reference and must preserve the leading credential.
            if (description && IsSearchQualifier(id.AsSpan(end))) return false;
            id = id[..end].Trim();
            key = Compact(id);
            if (key.Length == 0 || !purpose.Add(id, key)) return false;
        }
        if (HasShortSecret(id) || !ReferenceEquals(key, id) && HasShortSecret(key)) return true;
        foreach (var marker in IdentifierMarkers)
        {
            if (!marker.AtWordStart)
            {
                if (Holds(key, marker, description ? id : null)) return true;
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

    private static bool IsSearchQualifier(ReadOnlySpan<char> suffix)
    {
        var qualifier = suffix.Trim(" ()[]【】,，;；—–:：-".AsSpan());
        return qualifier.Equals("documentation search", StringComparison.OrdinalIgnoreCase)
            || qualifier.Equals("help search", StringComparison.OrdinalIgnoreCase)
            || qualifier.Equals("help center search", StringComparison.OrdinalIgnoreCase)
            || qualifier.Equals("knowledge base search", StringComparison.OrdinalIgnoreCase)
            || qualifier is "文档搜索" or "文檔搜尋" or "帮助检索" or "文件搜尋";
    }

    public static bool IsSecure(params string?[] markers)
    {
        var purpose = new FieldPurpose();
        foreach (var marker in markers)
        {
            if (!FieldMetadataNormalizer.TryFold(new FieldMetadata(marker, null, null), out var folded)
                || HasSensitiveMarker(folded.Id, ref purpose)) return true;
        }
        return purpose.Sensitive;
    }

    private static bool IsNonSecretKeyWord(ReadOnlySpan<char> tail) =>
        tail.StartsWith("board", StringComparison.OrdinalIgnoreCase)
        || tail.StartsWith("note", StringComparison.OrdinalIgnoreCase)
        || tail.StartsWith("word", StringComparison.OrdinalIgnoreCase)
        || tail.StartsWith("stroke", StringComparison.OrdinalIgnoreCase);

    // Map just this occurrence of "card" back to the original word. A second
    // card number in the same description must still be checked independently.
    private static bool IsOtherCard(string label, int compactOffset)
    {
        for (int i = 0, start = 0; i < label.Length; i++)
        {
            if (!char.IsLetterOrDigit(label[i])) { start = i + 1; continue; }
            if (compactOffset-- != 0) continue;
            var prefix = label.AsSpan(start, i - start);
            return prefix.Equals("post", StringComparison.OrdinalIgnoreCase)
                || prefix.Equals("flash", StringComparison.OrdinalIgnoreCase)
                || prefix.Equals("score", StringComparison.OrdinalIgnoreCase)
                || prefix.Equals("wild", StringComparison.OrdinalIgnoreCase);
        }
        return false;
    }

    /// <summary>True when <paramref name="sensitive"/> is in <paramref name="text"/>, ignoring case, where it counts.</summary>
    private static bool Holds(string text, Marker sensitive, string? description)
    {
        for (int at = text.IndexOf(sensitive.Text, StringComparison.OrdinalIgnoreCase); at >= 0;
             at = text.IndexOf(sensitive.Text, at + 1, StringComparison.OrdinalIgnoreCase))
        {
            if (sensitive.AtWordStart && at > 0 && char.IsLetterOrDigit(text[at - 1])) continue;
            int end = at + sensitive.Text.Length;
            // Compaction loses the difference between "postcard number" and
            // "post card number". Only exempt an intact non-payment noun in
            // a description. Joined IDs still count, as does a second card.
            if (sensitive.Text == "cardnumber" && description is not null && IsOtherCard(description, at))
                continue;
            if (end < text.Length && sensitive.NotBefore.Contains(text[end])) continue;
            // Compaction erases the boundary between API and keyboard. A whole
            // compound noun is not a key, even when it follows a service name.
            if (sensitive.Text.EndsWith("key", StringComparison.OrdinalIgnoreCase)
                && IsNonSecretKeyWord(text.AsSpan(end))) continue;
            return true;
        }
        return false;
    }
}
