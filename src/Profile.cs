using System.Text.Json;
using System.Text.Json.Serialization;

sealed record PointerSubset
{
    public string[] AddressLocals { get; init; } = [];
    public required string[] Roots { get; init; }
    public Dictionary<string, int[]> Borrow { get; init; } = [];
    public Dictionary<string, string> Intrinsics { get; init; } = [];
    public Dictionary<string, string> Redirect { get; init; } = [];
}

sealed record PackageAsset(string Id, string Version, string Asset);

sealed record Profile
{
    public PackageAsset? PackageInput { get; init; }
    [JsonIgnore] public bool InferManaged { get; init; }
    [JsonIgnore] public ManagedViewPlan? InferredViews { get; init; }
    public bool? AllowUnsafe { get; init; }
    [JsonIgnore] public bool Standard => Target is "netstandard2.0" or "netstandard2.1";
    [JsonIgnore] public bool ManagedAddresses => PointerSubset != null || FixedCalls.Length != 0 ||
        AddressImports.Count != 0 || ArrayBuffers.Count != 0 || ReadOnlyBytePins.Length != 0;
    [JsonIgnore] public bool UnsafeEnabled => AllowUnsafe ?? (Target != "wp7" && !ManagedAddresses);
    public Profile WithPolicy(string? option)
    {
        var result = option == null ? this : this with { AllowUnsafe = bool.Parse(option) };
        if (InferManaged && (result.UnsafeEnabled || Standard || CompatibleOnly || PointerSubset != null ||
            SelectMethods || Include.Length != 0 || Exclude.Length != 0))
            throw new InvalidDataException("Automatic managed lowering requires a complete, strict, safe net35/wp7 conversion.");
        if (result.UnsafeEnabled && (Target == "wp7" || ManagedAddresses))
            throw new InvalidDataException("WP7 and managed-address profiles require AllowUnsafe=false.");
        if (DesktopInterop && (Target != "net35" || !result.UnsafeEnabled))
            throw new InvalidDataException("DesktopInterop requires unsafe net35.");
        if (CheckedGenericCasts && (Target != "net35" || !result.UnsafeEnabled))
            throw new InvalidDataException("CheckedGenericCasts requires unsafe net35.");
        if ((InferNativeInlineBorrows || NativeInlineBorrows.Length != 0) &&
            (Target is not ("net35" or "netstandard2.0") || !result.UnsafeEnabled))
            throw new InvalidDataException("NativeInlineBorrows and InferNativeInlineBorrows require unsafe net35 or netstandard2.0.");
        if (InferNativeInlineBorrows && NativeInlineBorrows.Length != 0)
            throw new InvalidDataException("Choose inferred or explicit native inline borrows.");
        if (LowerSpanReturns && (Target is not ("net35" or "netstandard2.0") || !result.UnsafeEnabled || CompatibleOnly))
            throw new InvalidDataException("LowerSpanReturns requires strict unsafe net35 or netstandard2.0.");
        if ((ManagedPrimitiveViews.Length != 0 || ManagedPackedRecords.Length != 0) &&
            (result.UnsafeEnabled || Standard || CompatibleOnly))
            throw new InvalidDataException("ManagedPrimitiveViews requires strict managed net35/wp7.");
        if (LowerInlineIndexes && (Target is not ("net35" or "wp7") || result.UnsafeEnabled || CompatibleOnly))
            throw new InvalidDataException("LowerInlineIndexes requires strict managed net35 or wp7.");
        if (NoOptimization.Length != 0 && Target != "net35")
            throw new InvalidDataException("NoOptimization requires net35.");
        if ((LowerFixedByteBuffers || ManagedStreamWindows.Length != 0 || ManagedScalarSnapshots.Length != 0 ||
             ManagedScalarRecords.Length != 0 || RetireAddressHelpers.Length != 0)
            && (result.UnsafeEnabled || Standard || CompatibleOnly))
            throw new InvalidDataException("Managed stream windows, scalar snapshots and address retirement require strict managed net35/wp7.");
        return result;
    }
    public bool DesktopInterop { get; init; }
    public bool PruneIntrinsicHelpers { get; init; }
    public bool CheckedObjectCasts { get; init; }
    public bool CheckedGenericCasts { get; init; }
    public string[] PrivateReadOnlyContracts { get; init; } = [];
    public string[] NativeInlineBorrows { get; init; } = [];
    public bool InferNativeInlineBorrows { get; init; }
    public bool LowerSpanReturns { get; init; }
    public bool LowerInlineIndexes { get; init; }
    public string[] ExportInlineArrays { get; init; } = [];
    public string[] SnapshotDictionaries { get; init; } = [];
    public string[] RoundSingles { get; init; } = [];
    public string[] NoOptimization { get; init; } = [];
    public string[] SnapshotNativeBytes { get; init; } = [];
    public string[] CommitIntBytes { get; init; } = [];
    public string[] NativeImports { get; init; } = [];
    public string[] ReadOnlyBytePins { get; init; } = [];
    public string[] ManagedStreamWindows { get; init; } = [];
    public string[] ManagedScalarSnapshots { get; init; } = [];
    public string[] ManagedScalarRecords { get; init; } = [];
    public string[] RetireAddressHelpers { get; init; } = [];
    public string[] OpaqueTypeKeys { get; init; } = [];
    public bool LowerFixedByteBuffers { get; init; }
    public Dictionary<string, string> AddressImports { get; init; } = [];
    public string[] FixedCalls { get; init; } = [];
    public PointerSubset? PointerSubset { get; init; }
    public string Target { get; init; } = "net35";
    public string[] Include { get; init; } = [];
    public string[] MethodRoots { get; init; } = [];
    public bool PublicApiRoots { get; init; }
    [JsonIgnore] public bool SelectMethods => PublicApiRoots || MethodRoots.Length != 0;
    public string[] StaticContainers { get; init; } = [];
    public string[] ExternalTypes { get; init; } = [];
    public string[] EmptyArrayFields { get; init; } = [];
    public string[] Exclude { get; init; } = [];
    public string[] References { get; init; } = [];
    public string[] InternalsVisibleTo { get; init; } = [];
    public string[] FrameworkReferences { get; init; } = [];
    // Desktop assemblies shipped with CLR 2 live beside mscorlib, not in v3.5.
    public string FrameworkDirectory(string name, string clr, string refs) =>
        Target == "net35" && name is "System.Drawing" or "System.Windows.Forms" ? clr : refs;
    public Dictionary<string,string> Types { get; init; } = [];
    public Dictionary<string,string[]> RejectBodies { get; init; } = [];
    public bool RejectAsPlatformUnsupported { get; init; }
    public Dictionary<string,string[]> OmitMembers { get; init; } = [];
    public Dictionary<string,string> RedirectCalls { get; init; } = [];
    public string[] DropAttributes { get; init; } = [];
    public Dictionary<string,string> ArrayBuffers { get; init; } = [];
    public string[] ManagedPrimitiveViews { get; init; } = [];
    public string[] ManagedPackedRecords { get; init; } = [];
    public string[] WriteBackCasts { get; init; } = [];
    public string[] CopyCasts { get; init; } = [];
    public bool UnsignedCopy { get; init; }
    public bool CompatibleOnly { get; init; }
    public bool DropResources { get; init; }
    public static Profile Load(string value) => value switch
    {
        "net35" or "wp7" or "netstandard2.0" or "netstandard2.1" => new Profile { Target = value },
        _ => JsonSerializer.Deserialize<Profile>(File.ReadAllText(value), new JsonSerializerOptions
        {
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
        }) ?? throw new InvalidDataException(value)
    };
}
