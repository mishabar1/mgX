param([string]$Want)
# Wait until prod's client bundle carries the version $Want (polls every 20 s, up to 15 min).
for ($i = 0; $i -lt 45; $i++) {
  try {
    $html = (Invoke-WebRequest 'https://mg.mishabar.com/' -UseBasicParsing).Content
    $main = [regex]::Match($html, 'main-[A-Za-z0-9]+\.js').Value
    if ($main) {
      $js = (Invoke-WebRequest ('https://mg.mishabar.com/' + $main) -UseBasicParsing).Content
      if ($js.Contains($Want)) { "prod is $Want"; exit 0 }
    }
  } catch {}
  Start-Sleep 20
}
"prod is not $Want yet"
