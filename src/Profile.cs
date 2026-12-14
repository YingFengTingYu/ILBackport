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

sealed record Profile
{
    public bool DesktopInterop { get; init; }
    public string[] SnapshotNativeBytes { get; init; } = [];
    public string[] CommitIntBytes { get; init; } = [];
    public string[] NativeImports { get; init; } = [];
    public string[] ReadOnlyBytePins { get; init; } = [];
    public Dictionary<string, string> AddressImports { get; init; } = [];
    public string[] FixedCalls { get; init; } = [];
    public PointerSubset? PointerSubset { get; init; }
    public string Target { get; init; } = "net35";
    public string[] Include { get; init; } = [];
    public string[] Exclude { get; init; } = [];
    public string[] References { get; init; } = [];
    public string[] FrameworkReferences { get; init; } = [];
    public Dictionary<string,string> Types { get; init; } = [];
    public Dictionary<string,string[]> RejectBodies { get; init; } = [];
    public Dictionary<string,string[]> OmitMembers { get; init; } = [];
    public Dictionary<string,string> RedirectCalls { get; init; } = [];
    public string[] DropAttributes { get; init; } = [];
    public Dictionary<string,string> ArrayBuffers { get; init; } = [];
    public string[] WriteBackCasts { get; init; } = [];
    public string[] CopyCasts { get; init; } = [];
    public bool UnsignedCopy { get; init; }
    public bool CompatibleOnly { get; init; }
    public bool DropResources { get; init; }
    public static Profile Load(string value) => value switch
    {
        "net35" or "wp7" or "netstandard2.0" => new Profile { Target = value },
        _ => JsonSerializer.Deserialize<Profile>(File.ReadAllText(value), new JsonSerializerOptions
        {
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
        }) ?? throw new InvalidDataException(value)
    };
}
