# PhoneLink input helper: reads one command per line from stdin and
# performs mouse / keyboard / clipboard actions via input.cs.
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
$src = [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'input.cs'))
Add-Type -TypeDefinition $src -ReferencedAssemblies System.Windows.Forms
[Console]::Out.WriteLine('READY')
[Console]::Out.Flush()
while ($true) {
    $line = [Console]::In.ReadLine()
    if ($null -eq $line) { break }
    try {
        $r = [PhoneLink]::Run($line)
        if ($r) { [Console]::Out.WriteLine($r); [Console]::Out.Flush() }
    } catch {
        [Console]::Out.WriteLine("ERR`t" + $_.Exception.Message)
        [Console]::Out.Flush()
    }
}
