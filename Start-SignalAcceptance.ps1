$env:RUCM_SIGNAL_TEST_PROFILE = '1'
try {
    & (Join-Path $PSScriptRoot 'SS14.Launcher\bin\Debug\net10.0\SS14.Launcher.exe')
} finally {
    Remove-Item Env:RUCM_SIGNAL_TEST_PROFILE -ErrorAction SilentlyContinue
}
