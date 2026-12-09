namespace SptIl2CppDoctor.Core.Models;

public static class SchemaConstants
{
    public const int CurrentSchemaVersion = 1;
    public const string ToolInformationUri = "https://github.com/TerribleTurtle/spt-il2cpp-doctor";
    public const string RulesDocumentationBaseUri = ToolInformationUri + "/blob/main/docs/RULES.md";

    public static string BuildRuleHelpUri(string ruleId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ruleId);
        return $"{RulesDocumentationBaseUri}#{ruleId.ToLowerInvariant()}";
    }
}
