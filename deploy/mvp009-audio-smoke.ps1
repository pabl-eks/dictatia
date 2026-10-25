[CmdletBinding()]
param(
    [string]$ProjectName,
    [switch]$KeepResources
)

$ErrorActionPreference = 'Stop'
$composeFile = Join-Path $PSScriptRoot 'compose.yaml'
if ([string]::IsNullOrWhiteSpace($ProjectName)) {
    $ProjectName = "mvp009-smoke-$([Guid]::NewGuid().ToString('N').Substring(0, 8))"
}

$tempDirectory = Join-Path ([IO.Path]::GetTempPath()) "dictatia-mvp009-smoke-$([Guid]::NewGuid().ToString('N'))"
New-Item -ItemType Directory -Force -Path $tempDirectory | Out-Null
$apiImage = "${ProjectName}-api:latest"

function Invoke-DockerCommand {
    param([Parameter(Mandatory)][string[]]$Arguments)
    $output = & docker @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "Docker command failed: docker $($Arguments -join ' ')"
    }
    return $output
}

function Get-CsrfToken {
    $response = $http.GetAsync('/api/v1/auth/csrf').GetAwaiter().GetResult()
    if (-not $response.IsSuccessStatusCode) { throw "CSRF request failed with $([int]$response.StatusCode)." }
    return ($response.Content.ReadAsStringAsync().GetAwaiter().GetResult() | ConvertFrom-Json).token
}

function Send-JsonPost {
    param([string]$Path, [string]$Json, [string]$Token)
    $request = [Net.Http.HttpRequestMessage]::new([Net.Http.HttpMethod]::Post, $Path)
    $request.Headers.Add('X-CSRF-TOKEN', $Token)
    $request.Content = [Net.Http.StringContent]::new($Json, [Text.Encoding]::UTF8, 'application/json')
    return $http.SendAsync($request).GetAwaiter().GetResult()
}

function Download-Audio {
    param([string]$Path, [string]$TargetPath)
    $response = $http.GetAsync($Path).GetAwaiter().GetResult()
    $bytes = $response.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult()
    [IO.File]::WriteAllBytes($TargetPath, $bytes)
    return [pscustomobject]@{ Response = $response; Bytes = $bytes }
}

function Wait-ForApi {
    for ($attempt = 0; $attempt -lt 30; $attempt++) {
        try {
            $response = $http.GetAsync('/api/v1/auth/csrf').GetAwaiter().GetResult()
            if ([int]$response.StatusCode -eq 200) { return }
        } catch { }
        Start-Sleep -Seconds 1
    }
    throw 'The API did not become ready within 30 seconds.'
}

function Assert-OriginalDownload {
    param([string]$NoteId, [byte[]]$ExpectedBytes, [string]$TargetPath)
    $download = Download-Audio "/api/v1/private-notes/$NoteId/audio?format=original" $TargetPath
    if ([int]$download.Response.StatusCode -ne 200) { throw "Original download returned $([int]$download.Response.StatusCode)." }
    $expectedHash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($ExpectedBytes))
    $actualHash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($download.Bytes))
    if ($expectedHash -ne $actualHash) { throw 'Original audio bytes changed.' }
    return $download
}

$compose = @('compose', '-p', $ProjectName, '-f', $composeFile)
$http = $null
$httpHandler = $null
$fixturePath = Join-Path $tempDirectory 'recording.webm'
$originalPath = Join-Path $tempDirectory 'original-1.webm'
$originalPath2 = Join-Path $tempDirectory 'original-2.webm'
$mp3Path = Join-Path $tempDirectory 'converted.mp3'

try {
    Invoke-DockerCommand -Arguments ($compose + @('up', '-d', '--build', 'postgres', 'api'))
    Invoke-DockerCommand -Arguments @('run', '--rm', '--entrypoint', 'ffmpeg', '--mount', "type=bind,source=$tempDirectory,target=/data", $apiImage,
        '-hide_banner', '-loglevel', 'error', '-f', 'lavfi', '-i', 'sine=frequency=1000:duration=1', '-c:a', 'libopus', '-b:a', '32k', '-f', 'webm', '/data/recording.webm') | Out-Null

    $httpHandler = [Net.Http.HttpClientHandler]::new()
    $httpHandler.CookieContainer = [Net.CookieContainer]::new()
    $http = [Net.Http.HttpClient]::new($httpHandler)
    $http.BaseAddress = [Uri]'http://localhost:8080'
    Wait-ForApi

    $csrf = Get-CsrfToken
    $bootstrap = Send-JsonPost '/api/v1/auth/bootstrap' '{"email":"mvp009-smoke@example.com","displayName":"MVP009 Smoke","password":"Password123!"}' $csrf
    if ([int]$bootstrap.StatusCode -eq 409) {
        $login = Send-JsonPost '/api/v1/auth/login' '{"email":"mvp009-smoke@example.com","password":"Password123!"}' $csrf
        if ([int]$login.StatusCode -ne 204) { throw "Login returned $([int]$login.StatusCode)." }
    } elseif ([int]$bootstrap.StatusCode -ne 201) {
        throw "Bootstrap returned $([int]$bootstrap.StatusCode)."
    }

    $csrf = Get-CsrfToken
    $multipart = [Net.Http.MultipartFormDataContent]::new()
    $multipart.Add([Net.Http.StringContent]::new('Real WebM/Opus smoke test'), 'text')
    $audioFile = [IO.File]::OpenRead($fixturePath)
    try {
        $audio = [Net.Http.StreamContent]::new($audioFile)
        $audio.Headers.ContentType = [Net.Http.Headers.MediaTypeHeaderValue]::Parse('audio/webm;codecs=opus')
        $multipart.Add($audio, 'audio', 'recording.webm')
        $create = [Net.Http.HttpRequestMessage]::new([Net.Http.HttpMethod]::Post, '/api/v1/private-notes')
        $create.Headers.Add('X-CSRF-TOKEN', $csrf)
        $create.Headers.Add('Idempotency-Key', "mvp009-real-audio-$([Guid]::NewGuid().ToString('N'))")
        $create.Content = $multipart
        $created = $http.SendAsync($create).GetAwaiter().GetResult()
    } finally {
        $audioFile.Dispose()
    }
    if ([int]$created.StatusCode -ne 201) { throw "Create returned $([int]$created.StatusCode): $($created.Content.ReadAsStringAsync().GetAwaiter().GetResult())" }
    $note = $created.Content.ReadAsStringAsync().GetAwaiter().GetResult() | ConvertFrom-Json
    $noteId = $note.id.ToString()
    $metadata = $http.GetAsync("/api/v1/private-notes/$noteId").GetAwaiter().GetResult()
    if ([int]$metadata.StatusCode -ne 200) { throw "Metadata retrieval returned $([int]$metadata.StatusCode)." }
    $metadataEtag = $metadata.Headers.ETag.ToString()
    $fixtureBytes = [IO.File]::ReadAllBytes($fixturePath)
    $firstOriginal = Assert-OriginalDownload $noteId $fixtureBytes $originalPath
    $mp3 = Download-Audio "/api/v1/private-notes/$noteId/audio?format=mp3" $mp3Path
    if ([int]$mp3.Response.StatusCode -ne 200 -or $mp3.Response.Content.Headers.ContentType.MediaType -ne 'audio/mpeg') { throw 'MP3 conversion did not return HTTP 200 audio/mpeg.' }
    if ($mp3.Response.Content.Headers.ContentDisposition.ToString() -notmatch '\.mp3') { throw 'MP3 conversion did not return an .mp3 filename.' }
    $metadataAfterConversion = $http.GetAsync("/api/v1/private-notes/$noteId").GetAwaiter().GetResult()
    if ($metadataAfterConversion.Headers.ETag.ToString() -ne $metadataEtag) { throw 'Audio conversion changed note metadata or its ETag.' }
    $probe = Invoke-DockerCommand -Arguments @('run', '--rm', '--entrypoint', 'ffprobe', '--mount', "type=bind,source=$tempDirectory,target=/data", $apiImage,
        '-v', 'error', '-show_entries', 'format=format_name,duration', '-of', 'default=noprint_wrappers=1', '/data/converted.mp3')
    if (-not ($probe -match 'format_name=mp3')) { throw 'The converted file was not recognized as MP3.' }
    [void](Assert-OriginalDownload $noteId $fixtureBytes $originalPath2)

    $keyQuery = 'SELECT "AudioStorageKey" FROM dictatia."PrivateNotes" WHERE "Id" = ' + "'" + $noteId + "';"
    $storageKey = (Invoke-DockerCommand -Arguments ($compose + @('exec', '-T', 'postgres', 'psql', '-U', 'dictatia', '-d', 'dictatia', '-Atc', $keyQuery))).Trim()
    if ([string]::IsNullOrWhiteSpace($storageKey)) { throw 'The note did not persist an audio storage key.' }
    $anonymous = [Net.Http.HttpClient]::new()
    $direct = $anonymous.GetAsync("http://localhost:8080/private-data/private-note-audio/$storageKey").GetAwaiter().GetResult()
    if ([int]$direct.StatusCode -ne 404) { throw "Private storage was directly reachable with HTTP $([int]$direct.StatusCode)." }
    $storedFiles = Invoke-DockerCommand -Arguments ($compose + @('exec', '-T', 'api', 'sh', '-c', 'find /var/lib/dictatia/private-note-audio -maxdepth 1 -type f -printf "%f\n"'))
    if (($storedFiles | Where-Object { $_ -match '\.mp3$' }).Count -gt 0) { throw 'A permanent MP3 copy was found in private storage.' }
    $temporaryFiles = Invoke-DockerCommand -Arguments ($compose + @('exec', '-T', 'api', 'sh', '-c', 'find /tmp/dictatia-private-note-conversion -maxdepth 1 -type f -print 2>/dev/null || true'))
    if (-not [string]::IsNullOrWhiteSpace(($temporaryFiles -join '').Trim())) { throw 'Conversion temporary files were not cleaned.' }

    Invoke-DockerCommand -Arguments ($compose + @('restart', 'api')) | Out-Null
    Wait-ForApi
    $csrf = Get-CsrfToken
    $login = Send-JsonPost '/api/v1/auth/login' '{"email":"mvp009-smoke@example.com","password":"Password123!"}' $csrf
    if ([int]$login.StatusCode -ne 204) { throw "Login after restart returned $([int]$login.StatusCode)." }
    [void](Assert-OriginalDownload $noteId $fixtureBytes (Join-Path $tempDirectory 'restart.webm'))
    Invoke-DockerCommand -Arguments ($compose + @('up', '-d', '--no-build', '--force-recreate', 'api')) | Out-Null
    Wait-ForApi
    $csrf = Get-CsrfToken
    $login = Send-JsonPost '/api/v1/auth/login' '{"email":"mvp009-smoke@example.com","password":"Password123!"}' $csrf
    if ([int]$login.StatusCode -ne 204) { throw "Login after recreate returned $([int]$login.StatusCode)." }
    [void](Assert-OriginalDownload $noteId $fixtureBytes (Join-Path $tempDirectory 'recreate.webm'))

    [pscustomobject]@{
        Result = 'PASS'
        NoteId = $noteId
        OriginalBytes = $fixtureBytes.Length
        OriginalContentType = $firstOriginal.Response.Content.Headers.ContentType.MediaType
        Mp3ContentType = $mp3.Response.Content.Headers.ContentType.MediaType
        Mp3Probe = ($probe -join '; ')
        StorageKey = $storageKey
        DirectStaticStatus = [int]$direct.StatusCode
        Persistence = 'PASS after restart and API recreation without volume deletion'
        ProjectName = $ProjectName
    } | Format-List
}
finally {
    if ($http) { $http.Dispose() }
    if ($httpHandler) { $httpHandler.Dispose() }
    if (-not $KeepResources) {
        try { Invoke-DockerCommand -Arguments ($compose + @('down', '--volumes')) | Out-Null } catch { Write-Warning $_ }
    } else {
        Write-Host "Resources kept under Compose project '$ProjectName'."
    }
    Remove-Item -LiteralPath $tempDirectory -Recurse -Force -ErrorAction SilentlyContinue
}
