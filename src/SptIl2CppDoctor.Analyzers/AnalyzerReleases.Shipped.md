; Shipped analyzer releases
; https://github.com/dotnet/roslyn-analyzers/blob/main/src/Microsoft.CodeAnalysis.Analyzers/ReleaseTrackingAnalyzers.Help.md

## Release 0.2.0

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|-------
SPTIL001 | Lifecycle | Error | PluginLifecycleAnalyzer
SPTIL002 | Lifecycle | Error | PluginLifecycleAnalyzer
SPTIL003 | Manifest | Warning | BepInDependencyAnalyzer
SPTIL004 | Patching | Error | HarmonyPatchSafetyAnalyzer
SPTIL005 | Patching | Error | HarmonyPatchSafetyAnalyzer
SPTIL006 | Patching | Error | HarmonyPatchSafetyAnalyzer
SPTIL007 | Patching | Error | HarmonyPatchSafetyAnalyzer
SPTIL008 | Patching | Warning | HarmonyPatchSafetyAnalyzer
SPTIL009 | Patching | Warning | HarmonyPatchSafetyAnalyzer
SPTIL010 | ClassInjection | Error | ClassInjectionAnalyzer
SPTIL011 | ClassInjection | Warning | ClassInjectionAnalyzer
SPTIL012 | ClassInjection | Error | ClassInjectionAnalyzer
SPTIL013 | TypeBoundary | Error | Il2CppTypeBoundaryAnalyzer
SPTIL014 | RuntimeFootgun | Warning | AddDisposableAnalyzer
SPTIL015 | RuntimeFootgun | Warning | Il2CppValueTypeMutationAnalyzer
SPTIL016 | Serialization | Warning | NativeJsonModelAnalyzer
SPTIL017 | ClassInjection | Error | ClassInjectionAnalyzer
SPTIL018 | Serialization | Error | ManagedJsonOnIl2CppAnalyzer
SPTIL019 | Threading | Warning | Il2CppThreadScopeAnalyzer

## Release 1.0.0

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|-------
SPTIL020 | ClassInjection | Error | ClassInjectionAnalyzer
SPTIL021 | Reflection | Warning | Il2CppFieldReflectionAnalyzer
SPTIL022 | Lifecycle | Error | PluginLifecycleAnalyzer

## Release 1.1.0

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|-------
SPTIL023 | Threading | Warning | Il2CppTaskAwaitAnalyzer
SPTIL024 | ClassInjection | Warning | Il2CppInterfaceRegistrationAnalyzer

## Release 1.2.0

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|-------
SPTIL025 | ClassInjection | Warning | Il2CppGenericCustomEnumAnalyzer

## Release 1.3.0

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|-------
SPTIL026 | RuntimeFootgun | Warning | Il2CppOutBufferArrayAnalyzer
SPTIL027 | RuntimeFootgun | Warning | Il2CppConditionalWeakTableAnalyzer
SPTIL028 | Reflection | Warning | Il2CppReflectionTypeArrayAnalyzer
SPTIL029 | RuntimeFootgun | Warning | Il2CppInterfaceEqualityAnalyzer
SPTIL030 | ClassInjection | Error | ClassInjectionAnalyzer

## Release 1.4.0

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|-------
SPTIL031 | RuntimeFootgun | Error | Il2CppNullValueTypeSetterAnalyzer
SPTIL032 | ClassInjection | Error | PlainClassImplementsIl2CppInterfaceAnalyzer
SPTIL033 | Threading | Warning | Il2CppManagedLockAnalyzer
SPTIL034 | Reflection | Warning | Il2CppConstructorLookupAnalyzer
SPTIL035 | Patching | Error | HarmonyPatchSafetyAnalyzer
SPTIL037 | Patching | Warning | HarmonyPatchSafetyAnalyzer
