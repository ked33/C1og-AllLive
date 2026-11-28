#requires -Version 7.0
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$files = @(
    'AllLive.Core/Douyin.cs',
    'AllLive.Core/DouyinRoomPageParser.cs',
    'AllLive.Core/DouyinRoomRequestPolicy.cs',
    'AllLive.Core/DouyinCookieCache.cs',
    'AllLive.Core/DouyinStreamSelector.cs',
    'AllLive.Core/DouyinRequestGate.cs',
    'AllLive.Core/LiveStatusParser.cs',
    'AllLive.Core/Interface/ILiveSite.cs',
    'AllLive.Core/Interface/ILiveDanmaku.cs',
    'AllLive.Core/Helper/Utils.cs',
    'AllLive.Core/Helper/DouyinAbogus.cs',
    'AllLive.Core/Helper/DanmakuColor.cs',
    'AllLive.Core/Helper/CoreDebug.cs',
    '.github/tests/DouyinRoomLoadingTests.cs'
) | ForEach-Object { Join-Path $repo $_ }
$files += Get-ChildItem -LiteralPath (Join-Path $repo 'AllLive.Core/Models') -Filter '*.cs' -File | ForEach-Object FullName
$refs = @(Get-ChildItem -LiteralPath (Join-Path $PSHOME 'ref') -Filter '*.dll' -File | ForEach-Object FullName)
$refs += Join-Path $PSHOME 'Newtonsoft.Json.dll'
# Compile the real adapter and pure helpers. Only HTTP/account input/danmaku I/O are replaced.
# EscapeUriString is supported by the production netstandard2.0 target; the host marks it obsolete.
Add-Type -Path $files -ReferencedAssemblies $refs -CompilerOptions '/langversion:7.3', '/nowarn:0067,1701,SYSLIB0013'
[AllLive.Tests.DouyinRoomLoadingTests]::RunAsync().GetAwaiter().GetResult()
