namespace Koukei.Mpv;

public interface IMpvMediaProbe
{
    Task<MpvMediaInfo> ProbeAsync(
        string filePath,
        CancellationToken cancellationToken = default,
        bool includeAttachedPictures = true);
}
