namespace Hc2000.Z80;

/// <summary>
/// Direct non-virtual port handler for <see cref="Z80.RunPaged{TPort}"/> (compute-unit bursts,
/// hc2000-fast-emulation / hc2000-3d-real-time). Struct implementations allow the JIT to inline
/// port checks and local port reads/writes without delegate or interface dispatch.
/// </summary>
public interface IPagedPortHandler
{
    bool CanAccess(ushort port, bool write);
    byte Read(ushort port);
    void Write(ushort port, byte value);
}
