namespace Koukei.Application.Models;

public sealed class MediaVersionConflictException() : InvalidOperationException("MediaVersionRevisionConflict");
