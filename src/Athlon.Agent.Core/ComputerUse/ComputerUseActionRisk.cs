using System.Text.RegularExpressions;

namespace Athlon.Agent.Core.ComputerUse;

/// <summary>
/// Irreversible classes a local check can see without asking the planner.
///
/// The planner decides how to do the task. Whether this particular action sends, deletes, pays or
/// types into a password field is a bounded question, answered from the control's label and the key
/// about to be pressed. The text being typed is not consulted: the word "delete" inside a document
/// is not a delete action.
/// </summary>
public enum ComputerUseRiskClass
{
    None,
    Send,
    Delete,
    Purchase,
    Credential
}

public static class ComputerUseActionRisk
{
    private static readonly Regex SendLabel = new(
        @"(?<!\p{L})(send|post|publish|reply|share)(?!\p{L})|发送|发布|回复|提交",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex DeleteLabel = new(
        @"(?<!\p{L})(delete|remove|erase|discard)(?!\p{L})|删除|移除|清空",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex PurchaseLabel = new(
        @"(?<!\p{L})(pay|purchase|buy|checkout)(?!\p{L})|支付|付款|购买|下单",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex CredentialLabel = new(
        @"(?<!\p{L})(password|passwd|passcode)(?!\p{L})|密码",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex DeleteKey = new(
        @"(?<!\p{L})delete(?!\p{L})",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static ComputerUseRiskClass Classify(string? action, string? elementName, string? key)
    {
        if (!IsMutating(action))
        {
            return ComputerUseRiskClass.None;
        }

        var label = elementName ?? string.Empty;
        if (SendLabel.IsMatch(label))
        {
            return ComputerUseRiskClass.Send;
        }

        if (DeleteLabel.IsMatch(label) || DeleteKey.IsMatch(key ?? string.Empty))
        {
            return ComputerUseRiskClass.Delete;
        }

        if (PurchaseLabel.IsMatch(label))
        {
            return ComputerUseRiskClass.Purchase;
        }

        if (IsTextEntry(action) && CredentialLabel.IsMatch(label))
        {
            return ComputerUseRiskClass.Credential;
        }

        return ComputerUseRiskClass.None;
    }

    public static string ToWireValue(ComputerUseRiskClass risk) => risk switch
    {
        ComputerUseRiskClass.Send => "send",
        ComputerUseRiskClass.Delete => "delete",
        ComputerUseRiskClass.Purchase => "purchase",
        ComputerUseRiskClass.Credential => "credential",
        _ => "none"
    };

    private static bool IsMutating(string? action) => action is
        "click" or "double_click" or "right_click" or "invoke" or "type_text" or "set_value"
        or "key" or "hotkey" or "key_down" or "drag" or "perform_action";

    private static bool IsTextEntry(string? action) => action is "type_text" or "set_value";
}
