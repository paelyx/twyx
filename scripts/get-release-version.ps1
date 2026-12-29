[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $Value,
    [switch] $Tag
)

$number = '(?:0|[1-9][0-9]*)'
$prefix = if ($Tag) { 'v' } else { '' }
if ($Value -cnotmatch "\A$prefix($number\.$number\.$number(?:-(?:alpha|beta|rc)\.$number)?)\z") {
    throw "Expected $($prefix)MAJOR.MINOR.PATCH with an optional -alpha.N, -beta.N or -rc.N suffix."
}
$Matches[1]
