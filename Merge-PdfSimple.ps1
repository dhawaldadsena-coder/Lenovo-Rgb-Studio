param(
  [Parameter(Mandatory = $true)]
  [string[]]$InputFiles,

  [Parameter(Mandatory = $true)]
  [string]$OutputFile
)

$ErrorActionPreference = 'Stop'

function Get-AsciiText {
  param([byte[]]$Bytes)
  return [System.Text.Encoding]::ASCII.GetString($Bytes)
}

function Get-ObjectSlices {
  param([byte[]]$Bytes)

  $text = Get-AsciiText -Bytes $Bytes
  $startXrefMatch = [regex]::Match($text, 'startxref\s+(\d+)\s+%%EOF\s*$', [System.Text.RegularExpressions.RegexOptions]::Singleline)
  if (-not $startXrefMatch.Success) {
    throw 'Could not find startxref.'
  }

  $xrefOffset = [int]$startXrefMatch.Groups[1].Value
  $xrefText = Get-AsciiText -Bytes $Bytes[$xrefOffset..($Bytes.Length - 1)]

  if (-not $xrefText.StartsWith("xref`n") -and -not $xrefText.StartsWith("xref`r`n")) {
    throw 'Only classic xref tables are supported.'
  }

  $lines = $xrefText -split "`r?`n"
  $index = 1
  $entries = @()

  while ($index -lt $lines.Count) {
    $line = $lines[$index].Trim()
    if (-not $line) {
      $index++
      continue
    }

    if ($line -eq 'trailer') {
      break
    }

    $header = [regex]::Match($line, '^(\d+)\s+(\d+)$')
    if (-not $header.Success) {
      throw "Unexpected xref header line: $line"
    }

    $firstObj = [int]$header.Groups[1].Value
    $count = [int]$header.Groups[2].Value
    for ($i = 0; $i -lt $count; $i++) {
      $index++
      $entryLine = $lines[$index]
      $entry = [regex]::Match($entryLine, '^(\d{10})\s+(\d{5})\s+([nf])')
      if (-not $entry.Success) {
        throw "Unexpected xref entry line: $entryLine"
      }

      if ($entry.Groups[3].Value -eq 'n') {
        $entries += [pscustomobject]@{
          ObjectNumber = $firstObj + $i
          Offset = [int]$entry.Groups[1].Value
        }
      }
    }

    $index++
  }

  $entries = $entries | Sort-Object Offset
  $slices = @()
  for ($i = 0; $i -lt $entries.Count; $i++) {
    $start = $entries[$i].Offset
    $end = if ($i -lt $entries.Count - 1) { $entries[$i + 1].Offset } else { $xrefOffset }
    $length = $end - $start
    if ($length -le 0) {
      throw "Invalid object slice for object $($entries[$i].ObjectNumber)."
    }

    $sliceBytes = New-Object byte[] $length
    [Array]::Copy($Bytes, $start, $sliceBytes, 0, $length)
    $slices += [pscustomobject]@{
      ObjectNumber = $entries[$i].ObjectNumber
      Bytes = $sliceBytes
    }
  }

  return $slices
}

function Get-HeaderText {
  param([byte[]]$ObjectBytes)

  $streamMarker = [System.Text.Encoding]::ASCII.GetBytes("stream`n")
  $streamIndex = -1

  for ($i = 0; $i -le $ObjectBytes.Length - $streamMarker.Length; $i++) {
    $found = $true
    for ($j = 0; $j -lt $streamMarker.Length; $j++) {
      if ($ObjectBytes[$i + $j] -ne $streamMarker[$j]) {
        $found = $false
        break
      }
    }
    if ($found) {
      $streamIndex = $i
      break
    }
  }

  if ($streamIndex -ge 0) {
    return Get-AsciiText -Bytes $ObjectBytes[0..($streamIndex - 1)]
  }

  return Get-AsciiText -Bytes $ObjectBytes
}

function Replace-References {
  param(
    [string]$Text,
    [hashtable]$ReferenceMap
  )

  $result = $Text
  foreach ($oldNumber in ($ReferenceMap.Keys | Sort-Object { [int]$_ } -Descending)) {
    $newNumber = [int]$ReferenceMap[$oldNumber]
    $pattern = "(?<!\d)$oldNumber\s+0\s+R(?!\d)"
    $replacement = "$newNumber 0 R"
    $result = [regex]::Replace($result, $pattern, $replacement)
  }

  return $result
}

function Rewrite-Object {
  param(
    [byte[]]$ObjectBytes,
    [int]$OldObjectNumber,
    [int]$NewObjectNumber,
    [hashtable]$ReferenceMap,
    [int]$MasterPagesObjectNumber,
    [int]$OldPagesObjectNumber
  )

  $ascii = Get-AsciiText -Bytes $ObjectBytes
  $streamPos = $ascii.IndexOf("stream`n")

  if ($streamPos -ge 0) {
    $before = $ascii.Substring(0, $streamPos)
    $after = $ascii.Substring($streamPos)
    $before = [regex]::Replace($before, "^\s*$OldObjectNumber\s+0\s+obj", "$NewObjectNumber 0 obj")
    $before = Replace-References -Text $before -ReferenceMap $ReferenceMap
    if ($OldPagesObjectNumber -gt 0) {
      $before = [regex]::Replace($before, "/Parent\s+$OldPagesObjectNumber\s+0\s+R", "/Parent $MasterPagesObjectNumber 0 R")
    }
    return [System.Text.Encoding]::ASCII.GetBytes($before + $after)
  }

  $rewritten = [regex]::Replace($ascii, "^\s*$OldObjectNumber\s+0\s+obj", "$NewObjectNumber 0 obj")
  $rewritten = Replace-References -Text $rewritten -ReferenceMap $ReferenceMap
  if ($OldPagesObjectNumber -gt 0) {
    $rewritten = [regex]::Replace($rewritten, "/Parent\s+$OldPagesObjectNumber\s+0\s+R", "/Parent $MasterPagesObjectNumber 0 R")
  }
  return [System.Text.Encoding]::ASCII.GetBytes($rewritten)
}

function Add-ObjectBytes {
  param(
    [System.Collections.Generic.List[byte]]$Buffer,
    [System.Collections.Generic.List[pscustomobject]]$Offsets,
    [int]$ObjectNumber,
    [byte[]]$Bytes
  )

  $Offsets.Add([pscustomobject]@{
    ObjectNumber = $ObjectNumber
    Offset = $Buffer.Count
  })
  $Buffer.AddRange($Bytes)
}

$buffer = New-Object 'System.Collections.Generic.List[byte]'
$buffer.AddRange([System.Text.Encoding]::ASCII.GetBytes("%PDF-1.4`n"))

$objectOffsets = New-Object 'System.Collections.Generic.List[pscustomobject]'
$nextObjectNumber = 1
$pageObjectNumbers = New-Object 'System.Collections.Generic.List[int]'
$deferredObjects = New-Object 'System.Collections.Generic.List[pscustomobject]'

$masterPagesObjectNumber = 0
$catalogObjectNumber = 0
$infoObjectNumber = 0

foreach ($file in $InputFiles) {
  $resolved = (Resolve-Path $file).Path
  $pdfBytes = [System.IO.File]::ReadAllBytes($resolved)
  $slices = Get-ObjectSlices -Bytes $pdfBytes

  $objectTextMap = @{}
  foreach ($slice in $slices) {
    $objectTextMap[$slice.ObjectNumber] = Get-HeaderText -ObjectBytes $slice.Bytes
  }

  $pagesObject = $null
  $pageObjects = New-Object 'System.Collections.Generic.List[int]'
  foreach ($entry in $objectTextMap.GetEnumerator()) {
    $text = $entry.Value
    if ($text -match '/Type\s*/Pages\b') {
      $pagesObject = [int]$entry.Key
    } elseif ($text -match '/Type\s*/Page\b') {
      $pageObjects.Add([int]$entry.Key)
    }
  }

  if (-not $pagesObject) {
    throw "Could not find /Pages object in $resolved"
  }

  if ($pageObjects.Count -eq 0) {
    throw "Could not find /Page objects in $resolved"
  }

  $catalogObject = $null
  foreach ($entry in $objectTextMap.GetEnumerator()) {
    if ($entry.Value -match '/Type\s*/Catalog\b') {
      $catalogObject = [int]$entry.Key
      break
    }
  }

  if (-not $catalogObject) {
    throw "Could not find /Catalog object in $resolved"
  }

  $referenceMap = @{}
  foreach ($slice in $slices) {
    if ($slice.ObjectNumber -eq $pagesObject -or $slice.ObjectNumber -eq $catalogObject) {
      continue
    }

    $referenceMap[[string]$slice.ObjectNumber] = $nextObjectNumber
    $nextObjectNumber++
  }

  foreach ($pageObject in $pageObjects) {
    $pageObjectNumbers.Add([int]$referenceMap[[string]$pageObject])
  }

  foreach ($slice in $slices) {
    if ($slice.ObjectNumber -eq $pagesObject -or $slice.ObjectNumber -eq $catalogObject) {
      continue
    }

    $deferredObjects.Add([pscustomobject]@{
      OldObjectNumber = $slice.ObjectNumber
      NewObjectNumber = [int]$referenceMap[[string]$slice.ObjectNumber]
      Bytes = $slice.Bytes
      ReferenceMap = $referenceMap
      OldPagesObjectNumber = $pagesObject
    })
  }
}

$masterPagesObjectNumber = $nextObjectNumber
$nextObjectNumber++
$catalogObjectNumber = $nextObjectNumber
$nextObjectNumber++
$infoObjectNumber = $nextObjectNumber
$nextObjectNumber++

foreach ($entry in $deferredObjects | Sort-Object NewObjectNumber) {
  $rewrittenBytes = Rewrite-Object `
    -ObjectBytes $entry.Bytes `
    -OldObjectNumber $entry.OldObjectNumber `
    -NewObjectNumber $entry.NewObjectNumber `
    -ReferenceMap $entry.ReferenceMap `
    -MasterPagesObjectNumber $masterPagesObjectNumber `
    -OldPagesObjectNumber $entry.OldPagesObjectNumber
  Add-ObjectBytes -Buffer $buffer -Offsets $objectOffsets -ObjectNumber $entry.NewObjectNumber -Bytes $rewrittenBytes
}

$kids = ($pageObjectNumbers | ForEach-Object { "$_ 0 R" }) -join ' '
$pagesText = "$masterPagesObjectNumber 0 obj`n<< /Type /Pages /Kids [ $kids ] /Count $($pageObjectNumbers.Count) >>`nendobj`n"
Add-ObjectBytes -Buffer $buffer -Offsets $objectOffsets -ObjectNumber $masterPagesObjectNumber -Bytes ([System.Text.Encoding]::ASCII.GetBytes($pagesText))

$catalogText = "$catalogObjectNumber 0 obj`n<< /Type /Catalog /Pages $masterPagesObjectNumber 0 R >>`nendobj`n"
Add-ObjectBytes -Buffer $buffer -Offsets $objectOffsets -ObjectNumber $catalogObjectNumber -Bytes ([System.Text.Encoding]::ASCII.GetBytes($catalogText))

$now = (Get-Date).ToUniversalTime().ToString("yyyyMMddHHmmss")
$infoText = "$infoObjectNumber 0 obj`n<< /Producer (Codex Merge-PdfSimple.ps1) /CreationDate (D:$now+00'00') /ModDate (D:$now+00'00') >>`nendobj`n"
Add-ObjectBytes -Buffer $buffer -Offsets $objectOffsets -ObjectNumber $infoObjectNumber -Bytes ([System.Text.Encoding]::ASCII.GetBytes($infoText))

$xrefOffset = $buffer.Count
$maxObjectNumber = $infoObjectNumber
$xrefBuilder = New-Object System.Text.StringBuilder
[void]$xrefBuilder.Append("xref`n")
[void]$xrefBuilder.Append("0 $($maxObjectNumber + 1)`n")
[void]$xrefBuilder.Append("0000000000 65535 f `n")

$offsetLookup = @{}
foreach ($entry in $objectOffsets) {
  $offsetLookup[$entry.ObjectNumber] = $entry.Offset
}

for ($i = 1; $i -le $maxObjectNumber; $i++) {
  $offset = [int]$offsetLookup[$i]
  [void]$xrefBuilder.AppendFormat("{0:0000000000} 00000 n `n", $offset)
}

$trailer = "trailer`n<< /Size $($maxObjectNumber + 1) /Root $catalogObjectNumber 0 R /Info $infoObjectNumber 0 R >>`nstartxref`n$xrefOffset`n%%EOF`n"
$buffer.AddRange([System.Text.Encoding]::ASCII.GetBytes($xrefBuilder.ToString()))
$buffer.AddRange([System.Text.Encoding]::ASCII.GetBytes($trailer))

[System.IO.File]::WriteAllBytes($OutputFile, $buffer.ToArray())

$written = Get-Item $OutputFile
Write-Output "Merged $($InputFiles.Count) PDFs into $($written.FullName) ($($written.Length) bytes, $($pageObjectNumbers.Count) pages)."
