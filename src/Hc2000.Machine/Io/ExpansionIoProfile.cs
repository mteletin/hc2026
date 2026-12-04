using Hc2000.Machine.Expansion;
using Hc2000.Machine.Memory;

namespace Hc2000.Machine.Io;

public static class ExpansionIoProfile
{
    /// <summary>Add eight exact endpoints without rebuilding or broadening any existing row.</summary>
    public static IReadOnlyList<PortMapping> Compose(MachineProfile profile, HcMemory memory,
        IReadOnlyList<PortMapping> existing, ExpansionController controller)
    {
        ArgumentNullException.ThrowIfNull(profile); ArgumentNullException.ThrowIfNull(memory);
        ArgumentNullException.ThrowIfNull(existing); ArgumentNullException.ThrowIfNull(controller);
        profile.Validate();
        if (profile.Name is not ("hc2000-v2-paged-expansion-v1" or "hc2000-v2-paged-expansion-x5-v1"
            or "hc2000-v2-paged-expansion-x5-hdd-guest-v1"
            or "hc2000-v2-cpnet-v1" or "hc2000-v2-combined-workstation-v1" or "hc2000-v2-combined-workstation-v2")
            && !MachineProfile.IsFullWorkstation(profile.Name) ||
            profile.Memory with { RomProvenance = memory.Profile.RomProvenance } != memory.Profile)
            throw new ArgumentException("Expansion ports require their explicit matching profile.", nameof(profile));
        return [.. existing, .. controller.Mappings()];
    }
}
