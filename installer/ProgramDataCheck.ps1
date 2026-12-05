#requires -Version 5.1
param([Parameter(Mandatory)][string]$Path)

# ProgramData lets every user create folders, and the creator owns them. A ProgramData\OnlyWorkspace
# prepared by a standard user keeps its owner and that owner's rights over every ACL the setup grants,
# so the shared config.json would stay writable by them. The setup runs this before and after it
# protects the folder: any entry owned by someone else, or a link, stops it (exit 3).
$ErrorActionPreference = 'Stop'
# Administrators, SYSTEM, and the account running the setup (the owner when the "object creator" policy is set).
$allowed = @('S-1-5-32-544', 'S-1-5-18', [Security.Principal.WindowsIdentity]::GetCurrent().User.Value)

function Test-Entry([IO.FileSystemInfo]$Item) {
    $Item.Refresh()
    if ($Item.Attributes -band [IO.FileAttributes]::ReparsePoint) {
        Write-Output "Collegamento non ammesso in ProgramData\OnlyWorkspace: $($Item.FullName)"
        exit 3
    }
    $owner = $Item.GetAccessControl([Security.AccessControl.AccessControlSections]::Owner).
        GetOwner([Security.Principal.SecurityIdentifier]).Value
    if ($allowed -notcontains $owner) {
        Write-Output "Proprietario non ammesso ($owner) in ProgramData\OnlyWorkspace: $($Item.FullName)"
        exit 3
    }
    if ($Item -is [IO.DirectoryInfo]) {
        foreach ($child in $Item.EnumerateFileSystemInfos()) { Test-Entry $child }
    }
}

$root = [IO.DirectoryInfo]::new($Path)
if (!$root.Exists) {
    Write-Output "Cartella non trovata o non valida: $Path"
    exit 3
}
Test-Entry $root
exit 0
