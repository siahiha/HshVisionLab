#requires -Version 5.1
[CmdletBinding()]
param(
    [Parameter(Mandatory, Position = 0)]
    [string] $DatabasePath,
    [switch] $ImmutableBackup
)

$ErrorActionPreference = 'Stop'
$file = Get-Item -LiteralPath $DatabasePath
if ($file -isnot [System.IO.FileInfo]) { throw 'Supply the path to the events.db file.' }

# The Windows SQLite build exposes dbstat even on machines without sqlite3.exe.
if (-not ('HshDiagnostics.EventDatabaseReader' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;

namespace HshDiagnostics {
    public static class EventDatabaseReader {
        [DllImport("winsqlite3")] public static extern int sqlite3_open_v2(byte[] path, out IntPtr database, int flags, IntPtr vfs);
        [DllImport("winsqlite3")] public static extern int sqlite3_close(IntPtr database);
        [DllImport("winsqlite3")] public static extern int sqlite3_prepare16_v2(IntPtr database, [MarshalAs(UnmanagedType.LPWStr)] string sql, int bytes, out IntPtr statement, IntPtr tail);
        [DllImport("winsqlite3")] public static extern int sqlite3_step(IntPtr statement);
        [DllImport("winsqlite3")] public static extern int sqlite3_finalize(IntPtr statement);
        [DllImport("winsqlite3")] public static extern IntPtr sqlite3_column_text16(IntPtr statement, int column);
        [DllImport("winsqlite3")] public static extern long sqlite3_column_int64(IntPtr statement, int column);

        public static string Text(IntPtr statement, int column) {
            return Marshal.PtrToStringUni(sqlite3_column_text16(statement, column));
        }
    }
}
'@
}

$sql = @'
WITH sizes(section, kind, object_name, bytes, unused_bytes) AS (
    SELECT 0, 'database', 'Logical pages', page_count * page_size, freelist_count * page_size
    FROM pragma_page_count, pragma_page_size, pragma_freelist_count
    UNION ALL
    SELECT 1, coalesce(s.type, 'table'), d.name, d.pgsize, d.unused
    FROM dbstat('main', 1) AS d
    LEFT JOIN main.sqlite_schema AS s ON s.name = d.name AND s.type IN ('table', 'index')
)
SELECT kind, object_name, bytes, unused_bytes FROM sizes ORDER BY section, bytes DESC, object_name;
'@

$database = [IntPtr]::Zero
$statement = [IntPtr]::Zero
try {
    $name = $file.FullName
    $flags = 1 # SQLITE_OPEN_READONLY
    if ($ImmutableBackup) {
        if ([IO.File]::Exists($name + '-wal') -or [IO.File]::Exists($name + '-journal')) {
            throw 'The backup has a WAL or rollback journal. Use the normal read-only mode to include committed data.'
        }
        $name = [uri]::new($name).AbsoluteUri + '?immutable=1'
        $flags = $flags -bor 0x40 # SQLITE_OPEN_URI
    }
    $utf8Path = [Text.Encoding]::UTF8.GetBytes($name + [char]0)
    $code = [HshDiagnostics.EventDatabaseReader]::sqlite3_open_v2($utf8Path, [ref]$database, $flags, [IntPtr]::Zero)
    if ($code -ne 0) { throw "Cannot open the SQLite database read-only (SQLite code $code)." }
    $code = [HshDiagnostics.EventDatabaseReader]::sqlite3_prepare16_v2($database, $sql, -1, [ref]$statement, [IntPtr]::Zero)
    if ($code -ne 0) { throw "Cannot prepare the size report (SQLite code $code). The SQLite engine must support aggregate dbstat." }

    $wal = [System.IO.FileInfo]::new($file.FullName + '-wal')
    [pscustomobject]@{ Kind = 'file'; Name = 'Main file'; Bytes = $file.Length; UnusedBytes = $null }
    [pscustomobject]@{ Kind = 'file'; Name = 'WAL'; Bytes = $(if ($wal.Exists) { $wal.Length } else { 0 }); UnusedBytes = $null }
    while (($code = [HshDiagnostics.EventDatabaseReader]::sqlite3_step($statement)) -eq 100) { # SQLITE_ROW
        [pscustomobject]@{
            Kind        = [HshDiagnostics.EventDatabaseReader]::Text($statement, 0)
            Name        = [HshDiagnostics.EventDatabaseReader]::Text($statement, 1)
            Bytes       = [HshDiagnostics.EventDatabaseReader]::sqlite3_column_int64($statement, 2)
            UnusedBytes = [HshDiagnostics.EventDatabaseReader]::sqlite3_column_int64($statement, 3)
        }
    }
    if ($code -ne 101) { throw "Size report interrupted (SQLite code $code)." } # SQLITE_DONE
}
finally {
    if ($statement -ne [IntPtr]::Zero) { [void][HshDiagnostics.EventDatabaseReader]::sqlite3_finalize($statement) }
    if ($database -ne [IntPtr]::Zero) { [void][HshDiagnostics.EventDatabaseReader]::sqlite3_close($database) }
}
