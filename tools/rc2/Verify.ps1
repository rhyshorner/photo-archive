function Verify-Publication {
    $original = Join-Path $fixture 'archive\synthetic.jpg'
    $sidecar = "$original.xmp"
    $before = (Get-Content -Raw (Join-Path $fixture 'baseline.json') | ConvertFrom-Json).Original
    $preview = Get-Content -Raw -Encoding UTF8 (Join-Path $evidence 'preview.txt')
    $packet = $preview.Substring($preview.IndexOf('<x:xmpmeta')).Trim()
    $backup = @(Get-ChildItem -LiteralPath (Join-Path $fixture 'backup') -Recurse -File -Filter 'synthetic.jpg')
    if ($backup.Count -ne 1 -or !$preview.Contains($backup[0].FullName) -or !$preview.Contains($sidecar) -or
        !$preview.Contains("Original pathname: $original")) { throw 'Preview paths differ from actual paths' }
    $sourceHash = (Get-FileHash -LiteralPath $original).Hash
    $backupHash = (Get-FileHash -LiteralPath $backup[0].FullName).Hash
    $xmpHash = (Get-FileHash -LiteralPath $sidecar).Hash
    if ($sourceHash -ne $before -or $backupHash -ne $before -or !$preview.Contains($xmpHash) -or
        !$preview.Contains($before) -or $packet -cne [IO.File]::ReadAllText($sidecar)) {
        throw 'Source, backup or packet mismatch'
    }
    [xml]$xml = [IO.File]::ReadAllText($sidecar)
    $ns = New-Object Xml.XmlNamespaceManager($xml.NameTable)
    $ns.AddNamespace('dc','http://purl.org/dc/elements/1.1/')
    $ns.AddNamespace('ps','http://ns.adobe.com/photoshop/1.0/')
    $expected = @{
        'dc:title'='Revised harbour'; 'dc:description'='A synthetic scene & a test'
        'dc:rights'='Synthetic rights'; 'dc:creator'='Example Author'; 'dc:subject'='harbourtest'
        'ps:Credit'='Example Studio'; 'ps:Headline'='Harbour headline'
    }
    foreach ($field in $expected.Keys) {
        if ($xml.SelectSingleNode("//$field",$ns).InnerText -cne $expected[$field]) { throw "Mismatch in $field" }
    }
    [pscustomobject]@{Original=$before;After=$sourceHash;Backup=$backupHash;Xmp=$xmpHash} |
        ConvertTo-Json | Set-Content -Encoding UTF8 (Join-Path $evidence 'hashes.json')
    Record 'Published packet matches preview and all seven fields' 'independent XML + SHA256' 'passed' 'Source and backup match baseline. Published XMP matches exact preview.' 'hashes.json, preview.txt'
}
