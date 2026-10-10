namespace Koukei.Data;

internal static class SqliteStorageLocations
{
    internal const string CreateSql = """
        CREATE VIEW MediaFileLocations AS
        SELECT f.Id, r.Path || f.RelativePath AS Path, r.NormalizedPath || f.NormalizedRelativePath AS NormalizedPath
        FROM MediaFiles f JOIN StorageRoots r ON r.Id=f.StorageRootId;

        CREATE TRIGGER FileLocations_Insert BEFORE INSERT ON MediaFiles BEGIN
            SELECT CASE WHEN new.RelativePath='' OR new.RelativePath='.' OR new.RelativePath LIKE '/%' OR new.RelativePath LIKE '\%'
                OR instr(new.RelativePath, ':')>0 OR instr('/'||replace(new.RelativePath,'\','/')||'/', '/../')>0
                OR new.NormalizedRelativePath <> koukei_relative_key(new.RelativePath)
                THEN RAISE(ABORT, 'Invalid relative file location') END;
            SELECT CASE WHEN EXISTS (
                SELECT 1 FROM StorageRoots target, StorageRoots other JOIN MediaFiles f ON f.StorageRootId=other.Id
                AND f.NormalizedRelativePath=substr(target.NormalizedPath||new.NormalizedRelativePath,length(other.NormalizedPath)+1)
                WHERE target.Id=new.StorageRootId AND substr(target.NormalizedPath||new.NormalizedRelativePath,1,length(other.NormalizedPath))=other.NormalizedPath
            ) THEN RAISE(ABORT, 'Duplicate absolute file location') END;
        END;
        CREATE TRIGGER FileLocations_Update BEFORE UPDATE OF StorageRootId,RelativePath,NormalizedRelativePath ON MediaFiles BEGIN
            SELECT CASE WHEN new.RelativePath='' OR new.RelativePath='.' OR new.RelativePath LIKE '/%' OR new.RelativePath LIKE '\%'
                OR instr(new.RelativePath, ':')>0 OR instr('/'||replace(new.RelativePath,'\','/')||'/', '/../')>0
                OR new.NormalizedRelativePath <> koukei_relative_key(new.RelativePath)
                THEN RAISE(ABORT, 'Invalid relative file location') END;
            SELECT CASE WHEN EXISTS (
                SELECT 1 FROM StorageRoots target, StorageRoots other JOIN MediaFiles f ON f.StorageRootId=other.Id
                AND f.NormalizedRelativePath=substr(target.NormalizedPath||new.NormalizedRelativePath,length(other.NormalizedPath)+1)
                WHERE target.Id=new.StorageRootId AND f.Id<>new.Id AND substr(target.NormalizedPath||new.NormalizedRelativePath,1,length(other.NormalizedPath))=other.NormalizedPath
            ) THEN RAISE(ABORT, 'Duplicate absolute file location') END;
        END;
        CREATE TRIGGER FileLocations_RootInsert BEFORE INSERT ON StorageRoots BEGIN
            SELECT CASE WHEN NOT koukei_valid_storage_root(new.Path) OR new.NormalizedPath<>koukei_relative_key(new.Path)
                THEN RAISE(ABORT, 'Invalid storage root') END;
        END;
        CREATE TRIGGER FileLocations_RootUpdate BEFORE UPDATE OF Path,NormalizedPath ON StorageRoots BEGIN
            SELECT CASE WHEN NOT koukei_valid_storage_root(new.Path) OR new.NormalizedPath<>koukei_relative_key(new.Path)
                THEN RAISE(ABORT, 'Invalid storage root') END;
            SELECT CASE WHEN EXISTS (
                SELECT 1 FROM MediaFiles changed JOIN StorageRoots other ON other.Id<>new.Id
                JOIN MediaFiles existing ON existing.StorageRootId=other.Id
                    AND existing.NormalizedRelativePath=substr(new.NormalizedPath||changed.NormalizedRelativePath,length(other.NormalizedPath)+1)
                WHERE changed.StorageRootId=new.Id AND substr(new.NormalizedPath||changed.NormalizedRelativePath,1,length(other.NormalizedPath))=other.NormalizedPath
            ) THEN RAISE(ABORT, 'Duplicate absolute file location') END;
        END;
        """;

    internal const string SearchSql = """
        CREATE VIRTUAL TABLE MediaFilesSearch USING fts5(SearchText, tokenize='trigram');
        INSERT INTO MediaFilesSearch(rowid,SearchText) SELECT f.rowid,koukei_search_key(r.Path||f.RelativePath)
            FROM MediaFiles f JOIN StorageRoots r ON r.Id=f.StorageRootId;
        CREATE TRIGGER MediaFilesSearch_Insert AFTER INSERT ON MediaFiles BEGIN
            INSERT INTO MediaFilesSearch(rowid,SearchText) SELECT new.rowid,koukei_search_key(r.Path||new.RelativePath) FROM StorageRoots r WHERE r.Id=new.StorageRootId;
        END;
        CREATE TRIGGER MediaFilesSearch_Update AFTER UPDATE OF StorageRootId,RelativePath ON MediaFiles BEGIN
            DELETE FROM MediaFilesSearch WHERE rowid=old.rowid;
            INSERT INTO MediaFilesSearch(rowid,SearchText) SELECT new.rowid,koukei_search_key(r.Path||new.RelativePath) FROM StorageRoots r WHERE r.Id=new.StorageRootId;
        END;
        CREATE TRIGGER MediaFilesSearch_Delete AFTER DELETE ON MediaFiles BEGIN
            DELETE FROM MediaFilesSearch WHERE rowid=old.rowid;
        END;
        CREATE TRIGGER MediaFilesSearch_RootUpdate AFTER UPDATE OF Path ON StorageRoots BEGIN
            DELETE FROM MediaFilesSearch WHERE rowid IN (SELECT rowid FROM MediaFiles WHERE StorageRootId=new.Id);
            INSERT INTO MediaFilesSearch(rowid,SearchText) SELECT rowid,koukei_search_key(new.Path||RelativePath) FROM MediaFiles WHERE StorageRootId=new.Id;
        END;
        """;
}
