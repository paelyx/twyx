# Run only from the publication job, after both packages and CI have passed.
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
if ($env:GITHUB_EVENT_NAME -ne 'push' -or $env:GITHUB_REF_TYPE -ne 'tag') {
    throw 'Publication requires a tag push.'
}
$tag = $env:GITHUB_REF_NAME
$version = & "$PSScriptRoot/get-release-version.ps1" -Value $tag -Tag
$repo = $env:GITHUB_REPOSITORY
$pre = $version.Contains('-')

function Assert-TwyxTag {
    # Use the peeled commit when the tag is annotated.
    $ref = "refs/tags/$tag"
    $refs = @(git ls-remote --exit-code origin $ref "$ref^{}")
    $commit = ($refs[-1] -split "\s+")[0]
    if ($commit -cne $env:GITHUB_SHA -or (git rev-parse HEAD) -cne $env:GITHUB_SHA) {
        throw 'Remote tag or checkout differs from the tested commit.'
    }
}

Assert-TwyxTag
$releases = gh api --paginate "repos/$repo/releases?per_page=100" --jq '.[].tag_name'
if ($releases -ccontains $tag) {
    throw "A release or draft already exists for $tag. See README for recovery."
}

$base = "$env:GITHUB_SERVER_URL/$repo/blob/$tag"
$notes = @"
Twyx is a dual-pane terminal file manager for Windows. Choose x64 for Intel or AMD and ARM64 for Windows on Arm. Both builds include the .NET runtime.

Download the standalone EXE or extract the portable ZIP to a writable folder for local settings. Verify the download against SHA256SUMS.txt.

[Installation and checksums]($base/README.md#install-on-windows) · [Configuration guide for AI agents]($base/packaging/portable/AGENTS.md)
"@

$files = @(Get-ChildItem -LiteralPath dist -File)
$paths = $files.FullName
$options = @('--draft', '--verify-tag', '--generate-notes', '--title', "Twyx $tag", '--notes', $notes, '--target', $env:GITHUB_SHA)
if ($pre) { $options += '--prerelease' }
gh release create $tag @options @paths

$draft = gh release view $tag --json databaseId,isDraft,isPrerelease,tagName | ConvertFrom-Json
if (!$draft.isDraft -or $draft.isPrerelease -ne $pre -or $draft.tagName -cne $tag) {
    throw 'Unexpected release state. Inspect the draft before retrying.'
}
$endpoint = "repos/$repo/releases/$($draft.databaseId)"
$assets = (gh api $endpoint | ConvertFrom-Json).assets
if ($assets.Count -ne 5) { throw 'Incomplete draft.' }
foreach ($file in $files) {
    $asset = $assets | Where-Object name -CEQ $file.Name
    if ($asset.state -ne 'uploaded' -or $asset.digest -ne "sha256:$((Get-FileHash -LiteralPath $file.FullName).Hash)") {
        throw "Failed to verify uploaded asset $($file.Name)."
    }
}

Assert-TwyxTag
$latest = if ($pre) { 'false' } else { 'true' }
gh api --method PATCH $endpoint -F draft=false -f "make_latest=$latest" --jq '.html_url'
