; Unshipped analyzer release
; https://github.com/dotnet/roslyn-analyzers/blob/main/src/Microsoft.CodeAnalysis.Analyzers/ReleaseTrackingAnalyzers.Help.md

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|-------
SPTIL031 | RuntimeFootgun | Error | Il2CppNullValueTypeSetterAnalyzer
SPTIL032 | ClassInjection | Error | PlainClassImplementsIl2CppInterfaceAnalyzer
SPTIL033 | Threading | Warning | Il2CppManagedLockAnalyzer
SPTIL034 | Reflection | Warning | Il2CppConstructorLookupAnalyzer
SPTIL035 | Patching | Error | HarmonyPatchSafetyAnalyzer
SPTIL037 | Patching | Warning | HarmonyPatchSafetyAnalyzer
