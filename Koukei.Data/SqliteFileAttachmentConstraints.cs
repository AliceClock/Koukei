namespace Koukei.Data;

internal static class SqliteFileAttachmentConstraints
{
    internal static string CreateSql => string.Join("\n", new[] { "INSERT", "UPDATE OF OwnerFileId, AttachmentFileId" }
        .Select((action, index) => $$"""
        CREATE TRIGGER "FileAttachments_Cycle{{index}}" BEFORE {{action}} ON FileAttachments
        WHEN EXISTS (
            WITH RECURSIVE descendants(Id) AS (
                SELECT NEW.AttachmentFileId
                UNION SELECT link.AttachmentFileId FROM FileAttachments link
                    JOIN descendants d ON link.OwnerFileId = d.Id WHERE link.Id <> NEW.Id
            ) SELECT 1 FROM descendants WHERE Id = NEW.OwnerFileId
        ) BEGIN SELECT RAISE(ABORT, 'File attachment cycle'); END;
        """));
}
