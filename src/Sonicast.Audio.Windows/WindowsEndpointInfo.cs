using Sonicast.Core.Endpoints;

namespace Sonicast.Audio.Windows;

/// <summary>Windows endpoint details for inspection and display, projected to portable routing metadata.</summary>
public sealed record WindowsEndpointInfo : EndpointInfo
{
    // Unrelated built-in endpoints can share this machine-wide container.
    private static readonly Guid BuiltInContainerId = new("00000000-0000-0000-ffff-ffffffffffff");

    /// <summary>Creates metadata from Windows default roles and the device property store.</summary>
    public WindowsEndpointInfo(bool isDefaultConsole, bool isDefaultMultimedia, bool isDefaultCommunications, Guid? containerId)
    {
        IsDefaultConsole = isDefaultConsole;
        IsDefaultMultimedia = isDefaultMultimedia;
        IsDefaultCommunications = isDefaultCommunications;
        IsNative = isDefaultConsole || isDefaultMultimedia;
        ContainerId = containerId;
        DeviceGroupId = containerId == BuiltInContainerId ? null : containerId?.ToString("D");
    }

    /// <summary>Whether this is the Windows Console default.</summary>
    public bool IsDefaultConsole { get; }

    /// <summary>Whether this is the Windows Multimedia default.</summary>
    public bool IsDefaultMultimedia { get; }

    /// <summary>Whether this is the Windows Communications default.</summary>
    public bool IsDefaultCommunications { get; }

    /// <summary>Windows endpoint form factor.</summary>
    public string? FormFactor { get; init; }

    /// <summary>Raw Windows device container ID for diagnostics.</summary>
    public Guid? ContainerId { get; }
}
