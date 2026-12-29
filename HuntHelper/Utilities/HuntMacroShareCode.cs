using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace HuntHelper.Utilities;

/// <summary>
/// Compact export/import share code for shout templates (HHTMAC1:&lt;base64&gt;.&lt;8-hex sha256&gt;).
/// </summary>
public static class HuntMacroShareCode
{
    public const string Prefix = "HHTMAC1:";

    private sealed class Payload
    {
        public string? A { get; set; }
        public string? S { get; set; }
        public string? AName { get; set; }
        public string? SName { get; set; }
        public string? CurrentCallTemplate { get; set; }
        public string? AAuto80CallTemplate { get; set; }
        public string? TrafficMacroTemplate { get; set; }
        public string? SplitShoutTemplate { get; set; }
        public string? QueueShoutTemplate { get; set; }
        public string? TriggerThanksTemplate { get; set; }
        public string? JointThanksTemplate { get; set; }
        public Dictionary<string, string>? ReportTemplates { get; set; }
        public bool? SeparateFilteredHuntNames { get; set; }
        public string? RiftMacro { get; set; }
        public string? TransferMacroText { get; set; }
    }

    public static string Export(HuntPointMacroSettings settings, string? riftMacro = null)
    {
        var transfer = settings.Custom?.FirstOrDefault(m => m.Id == HuntPointMacroSettings.DefaultTransferMacroId)?.Text;
        var payload = new Payload
        {
            A = settings.A,
            S = settings.S,
            AName = settings.AName,
            SName = settings.SName,
            CurrentCallTemplate = settings.CurrentCallTemplate,
            AAuto80CallTemplate = settings.AAuto80CallTemplate,
            TrafficMacroTemplate = settings.TrafficMacroTemplate,
            SplitShoutTemplate = settings.SplitShoutTemplate,
            QueueShoutTemplate = settings.QueueShoutTemplate,
            TriggerThanksTemplate = settings.TriggerThanksTemplate,
            JointThanksTemplate = settings.JointThanksTemplate,
            ReportTemplates = settings.ReportTemplates != null ? new Dictionary<string, string>(settings.ReportTemplates) : null,
            SeparateFilteredHuntNames = settings.SeparateFilteredHuntNames,
            RiftMacro = riftMacro,
            TransferMacroText = !string.IsNullOrWhiteSpace(transfer) ? transfer : HuntPointMacroSettings.DefaultTransferMacroText,
        };
        var json = JsonConvert.SerializeObject(payload, Formatting.None);
        var bytes = Encoding.UTF8.GetBytes(json);
        var b64 = Convert.ToBase64String(bytes);
        var hash = ComputeShortHash(bytes);
        return $"{Prefix}{b64}.{hash}";
    }

    public static bool TryImport(
        string? rawCode,
        HuntPointMacroSettings settings,
        out string? riftMacro,
        out string error)
    {
        riftMacro = null;
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(rawCode))
        {
            error = "剪贴板为空，请先复制喊话宏配置码。";
            return false;
        }
        var trimmed = rawCode.Trim();
        if (!trimmed.StartsWith(Prefix, StringComparison.Ordinal))
        {
            error = "格式无效：不是 HHTMAC1 喊话宏配置码。";
            return false;
        }
        var body = trimmed[Prefix.Length..];
        var dot = body.LastIndexOf('.');
        if (dot <= 0 || dot >= body.Length - 1)
        {
            error = "配置码不完整，缺少校验码。";
            return false;
        }
        var b64 = body[..dot];
        var tag = body[(dot + 1)..];
        byte[] bytes;
        try { bytes = Convert.FromBase64String(b64); }
        catch { error = "配置码解码失败，可能被截断或包含多余字符。"; return false; }

        if (!string.Equals(ComputeShortHash(bytes), tag, StringComparison.OrdinalIgnoreCase))
        {
            error = "配置码校验失败，内容可能已被修改或截断。";
            return false;
        }

        Payload? payload;
        try { payload = JsonConvert.DeserializeObject<Payload>(Encoding.UTF8.GetString(bytes)); }
        catch { error = "配置码内容无法解析。"; return false; }
        if (payload == null)
        {
            error = "配置码内容为空。";
            return false;
        }

        if (!string.IsNullOrWhiteSpace(payload.A)) settings.A = payload.A;
        if (!string.IsNullOrWhiteSpace(payload.S)) settings.S = payload.S;
        if (!string.IsNullOrWhiteSpace(payload.AName)) settings.AName = payload.AName;
        if (!string.IsNullOrWhiteSpace(payload.SName)) settings.SName = payload.SName;
        if (!string.IsNullOrWhiteSpace(payload.CurrentCallTemplate)) settings.CurrentCallTemplate = payload.CurrentCallTemplate;
        if (!string.IsNullOrWhiteSpace(payload.AAuto80CallTemplate)) settings.AAuto80CallTemplate = payload.AAuto80CallTemplate;
        if (!string.IsNullOrWhiteSpace(payload.TrafficMacroTemplate)) settings.TrafficMacroTemplate = payload.TrafficMacroTemplate;
        if (!string.IsNullOrWhiteSpace(payload.SplitShoutTemplate)) settings.SplitShoutTemplate = payload.SplitShoutTemplate;
        if (!string.IsNullOrWhiteSpace(payload.QueueShoutTemplate)) settings.QueueShoutTemplate = payload.QueueShoutTemplate;
        if (!string.IsNullOrWhiteSpace(payload.TriggerThanksTemplate)) settings.TriggerThanksTemplate = payload.TriggerThanksTemplate;
        if (!string.IsNullOrWhiteSpace(payload.JointThanksTemplate)) settings.JointThanksTemplate = payload.JointThanksTemplate;
        if (payload.ReportTemplates != null) settings.ReportTemplates = new Dictionary<string, string>(payload.ReportTemplates);
        if (payload.SeparateFilteredHuntNames.HasValue) settings.SeparateFilteredHuntNames = payload.SeparateFilteredHuntNames.Value;
        if (!string.IsNullOrWhiteSpace(payload.TransferMacroText))
        {
            settings.Custom ??= new();
            var transfer = settings.Custom.FirstOrDefault(m => m.Id == HuntPointMacroSettings.DefaultTransferMacroId);
            if (transfer == null)
                settings.Custom.Add(new HuntCustomMacro { Id = HuntPointMacroSettings.DefaultTransferMacroId, Name = "转站宏", Text = payload.TransferMacroText });
            else
                transfer.Text = payload.TransferMacroText;
        }
        if (!string.IsNullOrWhiteSpace(payload.RiftMacro))
            riftMacro = payload.RiftMacro;
        settings.ShoutRevision++;
        return true;
    }

    private static string ComputeShortHash(byte[] bytes)
    {
        var digest = SHA256.HashData(bytes);
        return Convert.ToHexString(digest.AsSpan(0, 4));
    }
}
