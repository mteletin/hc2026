using Hc2000.Machine.Floppy;
using Hc2000.Machine.Storage;

namespace Hc2000.App.Network;

/// <summary>
/// Records the arm-time before-images of every physical disk region (floppy sector or HDD block)
/// touched while a package staging download is armed (design addendum 8). No full-image snapshot
/// is taken: the tracked write set is the diff. On verification pass the recorded regions are
/// discarded; on any failure every touched region is restored to its exact arm-time contents,
/// undoing the staged file, its directory entries, and any early rename or delete.
/// </summary>
internal sealed class DiskRegionWriteSet : IDisposable
{
    private readonly record struct FloppySectorKey(FloppyDrive Drive, int Cylinder, int Side, int SectorIndex);
    private readonly record struct FloppySectorBefore(byte[] Data, byte St1, byte St2);
    private readonly record struct HddBlockKey(byte Drive, uint Lba);

    private readonly Dictionary<FloppySectorKey, FloppySectorBefore> floppyBefore = new();
    private readonly Dictionary<HddBlockKey, byte[]> hddBefore = new();
    private readonly Action<FloppyDrive, DiskSector, int, int, int, byte, byte> onFloppyWrite;
    private readonly Action<byte, uint, byte[]> onHddWrite;
    private FloppyDrive? driveA, driveB;
    private BlockDiskPort? hdd;
    private bool armed;

    internal DiskRegionWriteSet()
    {
        onFloppyWrite = OnFloppyWrite;
        onHddWrite = OnHddWrite;
    }

    internal int TouchedRegionCount => floppyBefore.Count + hddBefore.Count;

    internal void Arm(FloppyDrive? floppyA, FloppyDrive? floppyB, BlockDiskPort? blockPort)
    {
        Disarm();
        driveA = floppyA;
        driveB = floppyB;
        hdd = blockPort;
        armed = true;
        if (driveA is not null) driveA.BeforeSectorWrite = onFloppyWrite;
        if (driveB is not null) driveB.BeforeSectorWrite = onFloppyWrite;
        if (hdd is not null) hdd.BeforeBlockWrite = onHddWrite;
    }

    internal void CommitAndDisarm()
    {
        Disarm();
        floppyBefore.Clear();
        hddBefore.Clear();
    }

    internal int RestoreAllAndDisarm()
    {
        Disarm();
        var count = 0;
        foreach (var (key, before) in floppyBefore)
        {
            key.Drive.RestoreSector(key.Cylinder, key.Side, key.SectorIndex, before.Data, before.St1, before.St2);
            count++;
        }
        if (hdd is not null)
        {
            foreach (var (key, before) in hddBefore)
            {
                hdd.RestoreBlock(key.Drive, key.Lba, before);
                count++;
            }
        }
        floppyBefore.Clear();
        hddBefore.Clear();
        return count;
    }

    private void OnFloppyWrite(FloppyDrive drive, DiskSector sector, int cylinder, int side, int index, byte st1, byte st2)
    {
        if (!armed) return;
        var key = new FloppySectorKey(drive, cylinder, side, index);
        if (!floppyBefore.ContainsKey(key))
            floppyBefore.Add(key, new((byte[])sector.Data.Clone(), st1, st2));
    }

    private void OnHddWrite(byte drive, uint lba, byte[] before)
    {
        if (!armed) return;
        var key = new HddBlockKey(drive, lba);
        if (!hddBefore.ContainsKey(key))
            hddBefore.Add(key, before);
    }

    private void Disarm()
    {
        armed = false;
        if (driveA is not null && ReferenceEquals(driveA.BeforeSectorWrite, onFloppyWrite))
            driveA.BeforeSectorWrite = null;
        if (driveB is not null && ReferenceEquals(driveB.BeforeSectorWrite, onFloppyWrite))
            driveB.BeforeSectorWrite = null;
        if (hdd is not null && ReferenceEquals(hdd.BeforeBlockWrite, onHddWrite))
            hdd.BeforeBlockWrite = null;
    }

    public void Dispose()
    {
        Disarm();
        floppyBefore.Clear();
        hddBefore.Clear();
    }
}
