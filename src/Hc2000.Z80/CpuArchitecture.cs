namespace Hc2000.Z80;

/// <summary>CPU ISA architecture selected for a Z80-family core.</summary>
public enum CpuArchitecture : byte
{
    /// <summary>Classic NMOS Zilog Z80 (faithful HC2000 v1/v2 default).</summary>
    Z80 = 0,
    /// <summary>Zilog Z180 / Hitachi HD64180 (hardware MLT, 1 MiB MMU, PRT, DMA, TRAP, faster Z180 timings).</summary>
    Z180 = 1,
    /// <summary>Zilog eZ80 (reserved for the dual-mode 24-bit ADL core).</summary>
    Ez80 = 2
}
