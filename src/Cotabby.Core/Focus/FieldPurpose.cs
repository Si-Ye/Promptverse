namespace Cotabby.Core.Focus;

/// <summary>
/// Accumulate evidence, never the combined text, across the properties of one control.
/// A proof and a purpose can occur in either order. Words keep their boundaries
/// (e.g. "signing" is not "sign in", "keyboard" is not "key").
/// </summary>
internal struct FieldPurpose
{
    [Flags]
    private enum Cue
    {
        Verify = 1, Proof = 2, Delivery = 4, Channel = 8,
        Service = 16, Key = 32, Recovery = 64, RecoveryMaterial = 128,
        Login = 256, Identity = 512, Payment = 1024, CardDetail = 2048,
        Action = 4096, Documentation = 8192, Count = 16384,
        Code = 32768, Confirm = 65536, Possession = 131072,
        Personal = 524288, Identifier = 1048576, Lock = 2097152, Combination = 4194304,
    }

    private Cue _evidence;
    private char _tail;

    private readonly bool Both(Cue a, Cue b) => (_evidence & a) != 0 && (_evidence & b) != 0;

    internal readonly bool Sensitive =>
        Both(Cue.Verify | Cue.Login, Cue.Proof | Cue.Code | Cue.Count)
        || Both(Cue.Delivery, Cue.Proof | Cue.Code)
        || Both(Cue.Channel, Cue.Proof | Cue.Code)
        || Both(Cue.Confirm, Cue.Proof | Cue.Code | Cue.Possession)
        || Both(Cue.Verify, Cue.Possession | Cue.Combination)
        || Both(Cue.Service, Cue.Key)
        || Both(Cue.Recovery, Cue.RecoveryMaterial | Cue.Key | Cue.Code | Cue.Proof)
        || Both(Cue.Login, Cue.Identity)
        || Both(Cue.Payment, Cue.CardDetail | Cue.Proof | Cue.Code)
        || Both(Cue.Personal, Cue.Identifier | Cue.Count)
        || Both(Cue.Lock, Cue.Combination | Cue.RecoveryMaterial | Cue.Code)
        || Both(Cue.Login, Cue.Key | Cue.Combination)
        || Both(Cue.Service, Cue.Combination) && Both(Cue.Action, Cue.Delivery);

    private static bool Any(string text, params ReadOnlySpan<string> stems)
    {
        foreach (var stem in stems)
            if (text.Contains(stem, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    // Recognize a complete, joined credential name even when the provider dropped
    // every case boundary. Never split arbitrary words containing "key" or "token".
    private static bool JoinedCredential(string word)
    {
        ReadOnlySpan<char> stem = word;
        // Only number suffixes attached to an otherwise complete identifier are
        // ignorable. Internal digits (such as the 2 in 2fa) keep their meaning.
        while (!stem.IsEmpty && char.IsAsciiDigit(stem[^1])) stem = stem[..^1];
        if (stem.EndsWith("input") || stem.EndsWith("field") || stem.EndsWith("value")) stem = stem[..^5];
        else if (stem.EndsWith("box")) stem = stem[..^3];
        while (!stem.IsEmpty && char.IsAsciiDigit(stem[^1])) stem = stem[..^1];
        if (stem.StartsWith("txt")) stem = stem[3..];
        else if (stem.StartsWith("input") || stem.StartsWith("field")) stem = stem[5..];
        if (stem.EndsWith("token")) stem = stem[..^5];
        else if (stem.EndsWith("secret")) stem = stem[..^6];
        else if (stem.EndsWith("key")) stem = stem[..^3];
        else return false;
        return stem is "access" or "refresh" or "session" or "bearer" or "oauth" or "auth"
            or "api" or "client" or "private" or "service" or "webhook" or "signing" or "encryption"
            or "decryption" or "decrypt" or "provisioning" or "registration";
    }

    // Only explicit writing/search purposes within this slot qualify. Never let a
    // separate "search" or "notes" attribute undo another slot's sensitive signal.
    internal bool Add(string text, string key)
    {
        // Camel splitting may leave "Token009" without its service prefix.
        Cue cues = key.Length is >= 5 and <= 96 && JoinedCredential(key.ToLowerInvariant())
            ? Cue.Service | Cue.Key : 0;
        string previous = "";
        bool prose = false;
        foreach (string word in FieldMetadataNormalizer.Words(text))
        {
            cues |= word switch
            {
                "verify" or "verification" or "authenticate" or "authentication" or "validate" or
                "validation" or "challenge" or "authorization" or "authorise" or "authorize" or
                "auth" or "authenticator" or "captcha" or "pairing" or "pair" => Cue.Verify,
                "trust" or "unlock" or "approval" or "mfa" or "2fa" => Cue.Verify | Cue.Lock,
                "safe" or "locker" or "vault" or "pickup" or "door" or "encrypted" => Cue.Lock,
                "combination" or "string" or "response" or "answer" => Cue.Combination,
                "passport" or "national" or "taxpayer" or "insurance" or "citizen" => Cue.Personal,
                "login" or "logon" or "signin" => Cue.Login,
                "in" or "on" when previous is "log" or "sign" => Cue.Login,
                "confirm" or "confirmation" or "approve" or "prove" or "match" => Cue.Confirm,
                "ownership" or "fob" or "dongle" => Cue.Possession,
                "digit" or "digits" => Cue.Proof,
                "otp" or "passkey" or "token" or "passcode" => Cue.Proof | Cue.Key,
                "code" when previous is "source" or "postal" or "promo" or "coupon" or "discount" => 0,
                "code" or "codes" => Cue.Code,
                "number" or "numbers" => Cue.Count | Cue.CardDetail,
                "numeric" => Cue.Count,
                "sent" or "received" or "texted" or "delivered" => Cue.Delivery,
                "sms" or "inbox" or "email" or "phone" or "mobile" or "mailbox" => Cue.Channel | Cue.Identity,
                "username" or "account" or "userid" or "user" or "handle" => Cue.Identity,
                "identifier" or "id" => Cue.Identity | Cue.Identifier,
                "api" or "access" or "service" or "client" or "bearer" or "oauth" or "session" or
                "refresh" or "application" or "private" or "webhook" or "signing" or "deployment" or
                "integration" or "developer" or "cloud" or "encryption" or "publishing" or "decryption"
                    or "decrypt" or "provisioning" or "registration" => Cue.Service,
                "secret" => Cue.Key,
                "cookie" or "key" or "credential" or "credentials" => Cue.Key,
                "recover" or "recovery" or "restore" or "reset" or "backup" or "seed" or "wallet" => Cue.Recovery,
                "phrase" or "words" or "mnemonic" => Cue.RecoveryMaterial,
                "card" or "payment" or "bank" or "debit" or "credit" or "transfer" or "billing" => Cue.Payment,
                "iban" => Cue.Payment | Cue.CardDetail,
                "expiry" or "expiration" or "expires" or "csc" or "accountnumber" => Cue.CardDetail,
                "enter" or "fill" or "paste" or "type" or "provide" or "repeat" or "submit" or "input" or "required" or "mandatory" => Cue.Action,
                "documentation" or "guide" or "tutorial" or "template" or "article" or "policy"
                    or "instructions" or "description" or "search" or "preview" or "headline" or "subject"
                    or "explainer" or "example" or "examples" or "caption" or "usage" or "metric" or "tutorials" => Cue.Documentation,
                _ when JoinedCredential(word) => Cue.Service | Cue.Key,
                _ => 0,
            };
            if (word is "template" or "caption" or "subject" or "article" or "search" or "headline") prose = true;
            previous = word;
        }
        if (Any(key, "oneuse", "onetime", "singleuse", "twofactor", "multifactor", "secondfactor",
            "twostep", "oneoff", "identitycheck", "securitycheck", "verifyby", "verifyyour", "identityproof", "verifydevice", "challengecode", "verification", "authentication", "onetimepass",
            "验证", "驗證", "核验", "核驗", "校验", "校驗", "认证", "認證", "校核", "核身", "复核", "覆核",
            "确认身份", "確認身分", "确认设备", "確認設備", "一次性", "动态口令", "動態口令",
            "授权", "授權", "双因素", "雙因素", "配对", "配對", "解锁", "解鎖")) cues |= Cue.Verify;
        if (Any(key, "登录", "登入", "登錄")) cues |= Cue.Login;
        if (Any(key, "短信", "簡訊", "短訊", "手機", "手机", "邮箱", "郵箱", "邮件", "郵件")) cues |= Cue.Channel | Cue.Identity;
        if (Any(key, "发送到", "傳送至", "發送至", "发到", "傳到", "收到", "寄到", "下发", "传送", "textmessage", "viatext")) cues |= Cue.Delivery;
        if (Any(key, "账号", "帳號", "账户", "帳戶", "用户名", "使用者名稱", "手机号", "邮箱", "登入名")) cues |= Cue.Identity;
        if (Any(key, "码", "碼", "代号", "代號", "loginCode", "authCode", "challengeCode")) cues |= Cue.Code;
        if (Any(key, "数字", "數字", "位数", "位數", "口令", "令牌", "权杖", "權杖", "securitykey", "应答", "應答", "动态码", "通行码")) cues |= Cue.Proof;
        if (Any(key, "服务", "服務", "应用", "應用", "接口", "访问", "存取", "客户", "客戶", "私有", "私密", "会话", "簽名", "签名", "存储", "发布", "回调",
            "注册", "註冊", "解密", "加密", "佈建", "预配")) cues |= Cue.Service;
        if (Any(key, "密钥", "密鑰", "金钥", "金鑰", "憑證", "凭据", "令牌", "权杖", "權杖", "机密", "secretkey")) cues |= Cue.Key;
        if (Any(key, "护照", "護照", "身份证", "身分證", "个人", "個人", "医保", "社会保障", "税务", "证件", "居民")) cues |= Cue.Personal;
        if (Any(key, "号码", "號碼", "编号", "編號", "证号", "識別號", "识别号", "账号", "帳號", "尾号")) cues |= Cue.Identifier;
        if (Any(key, "保险箱", "保險箱", "开锁", "解锁", "领取", "取件", "提取", "加密", "取回", "通关", "入会")) cues |= Cue.Lock;
        if (Any(key, "组合", "組合", "暗号", "口令", "字串", "数字", "數字", "通行码", "验证串", "驗證串")) cues |= Cue.Combination;
        if (Any(key, "备份", "備份", "找回", "復原", "恢复", "重置", "钱包", "錢包")) cues |= Cue.Recovery;
        if (Any(key, "助记词", "助記詞", "密语", "密語", "短语", "短語", "种子", "種子", "单词", "單詞")) cues |= Cue.RecoveryMaterial;
        if (Any(key, "付款", "支付", "信用卡", "账单", "转账", "轉帳", "银行", "銀行", "汇款", "匯款")) cues |= Cue.Payment;
        if (Any(key, "有效期", "到期日", "卡号", "卡號", "安全数字", "末四位", "号码", "號碼", "账号", "帳號")) cues |= Cue.CardDetail;
        if (Any(key, "输入", "輸入", "填入", "填写", "填寫", "粘贴", "貼上", "提交", "鍵入", "键入", "必填", "必输", "必輸", "必须填写", "請填", "请填")) cues |= Cue.Action;
        if (Any(key, "搜索", "搜寻", "搜尋", "检索", "查找", "教程", "说明", "說明", "用量", "描述", "文案", "模板", "标题", "標題", "范例", "示例", "指南", "政策", "规则", "規則", "预览", "预覽")) cues |= Cue.Documentation;

        // A code editor, dictionary or documentation search can mention a secret.
        // Direct value requests and explicit codes always take priority.
        if ((cues & Cue.Documentation) != 0 && (cues & Cue.Action) == 0
            && !CredentialFieldDetector.RequestsAccount(text)
            && !Any(key, "yourpassword", "yourcode", "yourkey", "yourtoken", "您的密码", "你的密码", "您的验证码",
                "您收到", "sentto", "wesent")
            && (prose || Any(key, "文案", "模板", "搜索", "检索", "标题", "標題")
                || !Any(key, "一次性", "onetime", "singleuse")))
            return false;
        // Providers can split a Chinese word between the label and its help.
        // Bridge just the edge of adjacent CJK fragments, not unrelated Latin words.
        if (_tail != '\0' && key.Length > 0)
        {
            if ((_tail, key[0]) is ('核', '身' or '验' or '驗') or ('验' or '驗', '证' or '證')
                or ('认' or '認', '证' or '證')) cues |= Cue.Verify;
            if ((_tail, key[0]) is ('密', '钥' or '鑰') or ('令', '牌')) cues |= Cue.Key;
        }
        _tail = key.Length > 0 && !char.IsAscii(key[^1]) ? key[^1] : '\0';
        _evidence |= cues;
        return true;
    }

    // Only the subject of an explicit writing instruction is incidental. Do
    // not discard an independent attribute or an instruction to supply a value.
    internal static bool IsWritingTask(string label)
    {
        var text = label.TrimStart();
        // A second clause may request an actual secret.
        if (text.AsSpan().IndexOfAny(":;：；\n\r".AsSpan()) >= 0) return false;
        if (text.StartsWith("write ", StringComparison.OrdinalIgnoreCase)
            || text.StartsWith("compose ", StringComparison.OrdinalIgnoreCase)
            || text.StartsWith("draft ", StringComparison.OrdinalIgnoreCase))
            return text.Contains(" about ", StringComparison.OrdinalIgnoreCase)
                && !Any(text, "your ", "enter ", "provide ", "paste ", "type ", "required", "submit ");

        return Any(text, "撰写", "撰寫", "编写", "編寫", "翻译", "翻譯")
            && Any(text, "文字", "文案", "译文", "譯文", "提示语", "提示語", "台词", "台詞")
            && !Any(text, "输入", "輸入", "填写", "填寫", "填入", "必填", "粘贴", "貼上", "提交", "您的", "你的");
    }
}
