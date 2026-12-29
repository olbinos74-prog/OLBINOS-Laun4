using System;
using System.Collections.Generic;

namespace OLBINOS.Laun4.Services
{
    /// <summary>
    /// Identifies how a mod declares its relationship with another mod.
    /// The original version expression is preserved for format-specific evaluation.
    /// </summary>
    public enum ModDependencyKind
    {
        Required,
        Recommended,
        Suggested,
        Conflicts,
        Breaks,
        Optional,
        Incompatible,
        Discouraged
    }

    /// <summary>
    /// The metadata format from which a JAR's mod declarations were read.
    /// </summary>
    public enum ModMetadataFormat
    {
        Unknown,
        Fabric,
        Quilt,
        Forge,
        NeoForge
    }

    /// <summary>
    /// A dependency or relationship declared by one mod in a JAR.
    /// OwnerModId identifies the declaring mod; ModId identifies the target mod.
    /// VersionRequirement is kept verbatim because formats use different range syntax.
    /// </summary>
    public sealed class ModDependencyMetadata
    {
        public string OwnerModId { get; init; } = "";
        public string ModId { get; init; } = "";
        public string VersionRequirement { get; init; } = "";
        public ModDependencyKind Kind { get; init; }
        public bool IsOptional { get; init; }
        public string Reason { get; init; } = "";
        public string Side { get; init; } = "";
        public string Ordering { get; init; } = "";
    }

    /// <summary>
    /// One mod declared by a JAR, including the dependencies owned by that mod.
    /// </summary>
    public sealed class ModDeclarationMetadata
    {
        public string ModId { get; init; } = "";
        public string ModVersion { get; init; } = "";
        public IReadOnlyList<ModDependencyMetadata> Dependencies { get; init; } =
            Array.Empty<ModDependencyMetadata>();
    }

    /// <summary>
    /// Metadata declarations extracted from a single mod JAR.
    /// A single archive may declare more than one mod.
    /// </summary>
    public sealed class ModJarMetadata
    {
        public ModMetadataFormat Format { get; init; }
        public IReadOnlyList<ModDeclarationMetadata> Mods { get; init; } =
            Array.Empty<ModDeclarationMetadata>();
    }
}
