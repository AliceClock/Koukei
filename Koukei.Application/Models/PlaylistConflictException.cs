namespace Koukei.Application.Models;

public sealed class PlaylistConflictException() : InvalidOperationException("PlaylistRevisionConflict");
