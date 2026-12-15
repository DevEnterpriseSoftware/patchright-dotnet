#!/usr/bin/env pwsh
<#
.SYNOPSIS
    Test workflow for Patchright .NET
.DESCRIPTION
    This script builds Patchright .NET, applies test modifications, and runs tests.
.EXAMPLE
    .\test.ps1
    .\test.ps1 -DriverVersion 1.57.0
#>

param(
    [string]$DriverVersion,
    [string]$PlaywrightVersion  # Playwright .NET major.minor release branch (e.g. 1.64); defaults to the latest release
)

$ErrorActionPreference = "Stop"

# Define replacement dictionary (see BUGS.md for details)
# Each entry is @('find', 'replace') - array of pairs supports case-sensitive keys that differ only by case
$replacements = @(
    @(' [PlaywrightTest("", "")]', '//[PlaywrightTest("", "")]'),
    @(' [PlaywrightTest("browsercontext-events.spec.ts", "console event should work")]', ' //[PlaywrightTest("browsercontext-events.spec.ts", "console event should work")]'),
    @(' [PlaywrightTest("browsercontext-events.spec.ts", "console event should work in popup")]', ' //[PlaywrightTest("browsercontext-events.spec.ts", "console event should work in popup")]'),
    @(' [PlaywrightTest("browsercontext-events.spec.ts", "console event should work in popup 2")]', ' //[PlaywrightTest("browsercontext-events.spec.ts", "console event should work in popup 2")]'),
    @(' [PlaywrightTest("browsercontext-events.spec.ts", "console event should work in immediately closed popup")]', ' //[PlaywrightTest("browsercontext-events.spec.ts", "console event should work in immediately closed popup")]'),
    @(' [PlaywrightTest("browsercontext-service-worker-policy.spec.ts", "blocks service worker registration")]', ' //[PlaywrightTest("browsercontext-service-worker-policy.spec.ts", "blocks service worker registration")]'),
    @(' [PlaywrightTest("browsercontext-viewport-mobile.spec.ts", "should fire orientationchange event")]', ' //[PlaywrightTest("browsercontext-viewport-mobile.spec.ts", "should fire orientationchange event")]'),
    @(' [PlaywrightTest("geolocation.spec.ts", "watchPosition should be notified")]', ' //[PlaywrightTest("geolocation.spec.ts", "watchPosition should be notified")]'),
    @(' [PlaywrightTest("page-click.spec.ts", "should click offscreen buttons")]', ' //[PlaywrightTest("page-click.spec.ts", "should click offscreen buttons")] '),
    @(' [PlaywrightTest("page-event-console.spec.ts", "consoleMessages should work")]', ' //[PlaywrightTest("page-event-console.spec.ts", "consoleMessages should work")]'),
    @(' [PlaywrightTest("page-event-console.spec.ts", "clearConsoleMessages should work")]', ' //[PlaywrightTest("page-event-console.spec.ts", "clearConsoleMessages should work")]'),
    @(' [PlaywrightTest("page-event-console.spec.ts", "should have timestamp")]', ' //[PlaywrightTest("page-event-console.spec.ts", "should have timestamp")]'),
    @(' [PlaywrightTest("page-event-console.spec.ts", "consoleMessages sinceNavigation filter should work")]', ' //[PlaywrightTest("page-event-console.spec.ts", "consoleMessages sinceNavigation filter should work")]'),
    @(' [PlaywrightTest("page-event-console.spec.ts", "should emit same log twice")]', ' //[PlaywrightTest("page-event-console.spec.ts", "should emit same log twice")]'),
    @(' [PlaywrightTest("page-event-console.spec.ts", "should have location for console API calls")]', ' //[PlaywrightTest("page-event-console.spec.ts", "should have location for console API calls")]'),
    @(' [PlaywrightTest("page-event-console.spec.ts", "should not fail for window object")]', ' //[PlaywrightTest("page-event-console.spec.ts", "should not fail for window object")]'),
    @(' [PlaywrightTest("page-event-console.spec.ts", "should work")]', ' //[PlaywrightTest("page-event-console.spec.ts", "should work")]'),
    @(' [PlaywrightTest("page-event-console.spec.ts", "should work for different console API calls")]', ' //[PlaywrightTest("page-event-console.spec.ts", "should work for different console API calls")]'),
    @(' [PlaywrightTest("page-event-pageerror.spec.ts", "should fire")]', ' //[PlaywrightTest("page-event-pageerror.spec.ts", "should fire")]'),
    @(' [PlaywrightTest("page-event-pageerror.spec.ts", "should handle odd values")]', ' //[PlaywrightTest("page-event-pageerror.spec.ts", "should handle odd values")]'),
    @(' [PlaywrightTest("page-event-pageerror.spec.ts", "should handle object")]', ' //[PlaywrightTest("page-event-pageerror.spec.ts", "should handle object")]'),
    @(' [PlaywrightTest("page-event-pageerror.spec.ts", "should handle window")]', ' //[PlaywrightTest("page-event-pageerror.spec.ts", "should handle window")]'),
    @(' [PlaywrightTest("page-event-pageerror.spec.ts", "pageErrors should work")]', ' //[PlaywrightTest("page-event-pageerror.spec.ts", "pageErrors should work")]'),
    @(' [PlaywrightTest("workers.spec.ts", "should have JSHandles for console logs")]', ' //[PlaywrightTest("workers.spec.ts", "should have JSHandles for console logs")]'),
    @(' [PlaywrightTest("workers.spec.ts", "should report console logs")]', ' //[PlaywrightTest("workers.spec.ts", "should report console logs")]'),
    @(' [PlaywrightTest("workers.spec.ts", "should report errors")]', ' //[PlaywrightTest("workers.spec.ts", "should report errors")]'),
    @(' [PlaywrightTest("workers.spec.ts", "should report console event on the worker")]', '//[PlaywrightTest("workers.spec.ts", "should report console event on the worker")]'),
    @(' [PlaywrightTest("workers.spec.ts", "should report console event on the worker when not listening on page or context")]', '//[PlaywrightTest("workers.spec.ts", "should report console event on the worker when not listening on page or context")]'),
    @(' [PlaywrightTest("browsercontext-events.spec.ts", "weberror event should work")]', ' //[PlaywrightTest("browsercontext-events.spec.ts", "weberror event should work")]'),
    @(' [PlaywrightTest("browsercontext-events.spec.ts", "weberror event should include location")]', ' //[PlaywrightTest("browsercontext-events.spec.ts", "weberror event should include location")]'),
    @(' [PlaywrightTest("route-web-socket.spec.ts", "should emit close upon frame navigation")]', ' //[PlaywrightTest("route-web-socket.spec.ts", "should emit close upon frame navigation")]'),
    @(' [PlaywrightTest("route-web-socket.spec.ts", "should not throw after page closure")]', ' //[PlaywrightTest("route-web-socket.spec.ts", "should not throw after page closure")]'),
    @(' [PlaywrightTest("page-route-web-socket.spec.ts", "should pattern match")]', ' //[PlaywrightTest("page-route-web-socket.spec.ts", "should pattern match")]'),
    @(' [PlaywrightTest("page-route-web-socket.spec.ts", "should work with baseURL")]', ' //[PlaywrightTest("page-route-web-socket.spec.ts", "should work with baseURL")]'),
    @(' [PlaywrightTest("page-route-web-socket.spec.ts", "should work without server")]', ' //[PlaywrightTest("page-route-web-socket.spec.ts", "should work without server")]'),
    @(' [PlaywrightTest("page-route-web-socket.spec.ts", "should work with server")]', ' //[PlaywrightTest("page-route-web-socket.spec.ts", "should work with server")]'),
    @(' [PlaywrightTest("page-route-web-socket.spec.ts", "should work with ws.close")]', ' //[PlaywrightTest("page-route-web-socket.spec.ts", "should work with ws.close")]'),
    @(' [PlaywrightTest("page-route-web-socket.spec.ts", "should work with no trailing slash")]', '//[PlaywrightTest("page-route-web-socket.spec.ts", "should work with no trailing slash")]'),
    @(' [PlaywrightTest("page-route-web-socket.spec.ts", "should expose protocols to the route handler")]', '//[PlaywrightTest("page-route-web-socket.spec.ts", "should expose protocols to the route handler")]'),
    @(' [PlaywrightTest("page-network-request.spec.ts", "should report raw headers")]', ' //[PlaywrightTest("page-network-request.spec.ts", "should report raw headers")]'),
    @(' [PlaywrightTest("page-expose-function.spec.ts", "should be callable from-inside addInitScript")]', ' //[PlaywrightTest("page-expose-function.spec.ts", "should be callable from-inside addInitScript")]'),
    @(' [PlaywrightTest("popup.spec.ts", "BrowserContext.addInitScript should apply to an in-process popup")]', ' //[PlaywrightTest("popup.spec.ts", "BrowserContext.addInitScript should apply to an in-process popup")]'),
    @(' [PlaywrightTest("popup.spec.ts", "should expose function from browser context")]', '//[PlaywrightTest("popup.spec.ts", "should expose function from browser context")]'),
    @(' [PlaywrightTest("browsercontext-basic.spec.ts", "should disable javascript")]', '//[PlaywrightTest("browsercontext-basic.spec.ts", "should disable javascript")]'),
    @(' [PlaywrightTest("page-add-script-tag.spec.ts", "should include sourceURL when path is provided")]', ' //[PlaywrightTest("page-add-script-tag.spec.ts", "should include sourceURL when path is provided")]'),
    @(' [PlaywrightTest("page-wait-for-function.spec.tsPageWaitForFunctionTests", "should work when resolved right before execution context disposal")]', '//[PlaywrightTest("page-wait-for-function.spec.tsPageWaitForFunctionTests", "should work when resolved right before execution context disposal")]'),
    @(' [PlaywrightTest("page-add-init-script.spec.ts", "should work with CSP")]', '//[PlaywrightTest("page-add-init-script.spec.ts", "should work with CSP")]'),
    @(' [PlaywrightTest("page-event-pageerror.spec.ts", "should contain sourceURL")]', ' //[PlaywrightTest("page-event-pageerror.spec.ts", "should contain sourceURL")]'),

# Replacements
    @('window.open(''about:blank'')', 'window.open(''https://deventerprise.com/blank.html'')'),
    @('  await Page.GotoAsync("about:blank")', '  await Page.GotoAsync("https://deventerprise.com/blank.html")'),
    @('  await page.GotoAsync("about:blank")', '  await page.GotoAsync("https://deventerprise.com/blank.html")'),
    @('GotoAsync("data:text/html,")', 'GotoAsync("https://deventerprise.com/blank.html")'),
    @('Assert.AreEqual("about:blank", popup.Url)', 'Assert.AreEqual("https://deventerprise.com/blank.html", popup.Url)'),
    @('Assert.AreEqual("about:blank", await page.EvaluateAsync<string>("window.location.href"));', 'Assert.AreEqual("https://deventerprise.com/blank.html", await page.EvaluateAsync<string>("window.location.href"));'),
    @(' === div"', ' === document.querySelector(''div'')"'),
    @('Page.EvaluateAsync("() => {}")', 'Page.EvaluateAsync("() => {}", isolatedContext: true)'),
    #@('{protocol}://localhost:{port}', '{protocol}://127.0.0.1:{port}'),

# Broken Assertions
    @(' [PlaywrightTest("playwright-test/playwright.expect.spec.ts", "should support toBeEnabled")]', '//[PlaywrightTest("playwright-test/playwright.expect.spec.ts", "should support toBeEnabled")]'),
    @(' [PlaywrightTest("playwright-test/playwright.expect.spec.ts", "should support toBeVisible")]', '//[PlaywrightTest("playwright-test/playwright.expect.spec.ts", "should support toBeVisible")]'),
    @(' [PlaywrightTest("page/expect-misc.spec.ts", "strict mode violation error format")]', '//[PlaywrightTest("page/expect-misc.spec.ts", "strict mode violation error format")]'),
    @(' [PlaywrightTest("page/expect-boolean.spec.ts", "toBeAttached > eventually with not")]', '//[PlaywrightTest("page/expect-boolean.spec.ts", "toBeAttached > eventually with not")]'),
    @(' [PlaywrightTest("page/expect-boolean.spec.ts", "toBeAttached > fail")]', '//[PlaywrightTest("page/expect-boolean.spec.ts", "toBeAttached > fail")]'),
    @(' [PlaywrightTest("page/expect-boolean.spec.ts", "toBeAttached > fail with not")]', '//[PlaywrightTest("page/expect-boolean.spec.ts", "toBeAttached > fail with not")]'),
    @(' [PlaywrightTest("page/expect-boolean.spec.ts", "toBeAttached > fail with impossible timeout .not")]', '//[PlaywrightTest("page/expect-boolean.spec.ts", "toBeAttached > fail with impossible timeout .not")]'),
    @(' [PlaywrightTest("page/expect-boolean.spec.ts", "toBeAttached > over navigation")]', '//[PlaywrightTest("page/expect-boolean.spec.ts", "toBeAttached > over navigation")]'),
    @(' [PlaywrightTest("page/expect-boolean.spec.ts", "toBeAttached > with not")]', '//[PlaywrightTest("page/expect-boolean.spec.ts", "toBeAttached > with not")]'),
    @(' [PlaywrightTest("locator-frame.spec.ts", "should not wait for frame")]', '//[PlaywrightTest("locator-frame.spec.ts", "should not wait for frame")]'),
    @(' [PlaywrightTest("locator-frame.spec.ts", "should not wait for frame 2")]', '//[PlaywrightTest("locator-frame.spec.ts", "should not wait for frame 2")]'),
    @(' [PlaywrightTest("locator-frame.spec.ts", "should not wait for frame 3")]', '//[PlaywrightTest("locator-frame.spec.ts", "should not wait for frame 3")]'),
    @(' [PlaywrightTest("locator-frame.spec.ts", "should wait for frame to go")]', '//[PlaywrightTest("locator-frame.spec.ts", "should wait for frame to go")]'),
    @(' [PlaywrightTest("locator-query.spec.ts", "should filter by regex with a single quote")]', '//[PlaywrightTest("locator-query.spec.ts", "should filter by regex with a single quote")]'),
    @(' [PlaywrightTest("page/expect-boolean.spec.ts", "toBeAttached > with frameLocator")]', '//[PlaywrightTest("page/expect-boolean.spec.ts", "toBeAttached > with frameLocator")]'), # This test makes no sense because async methods execute before being awaited so it will always fail.

# Inconsistent tests
    @(' [PlaywrightTest("resource-timing.spec.ts", "should work when serving from memory cache")]', '//[PlaywrightTest("resource-timing.spec.ts", "should work when serving from memory cache")]'),
    @(' [PlaywrightTest("tracing.spec.ts", "should collect trace with resources, but no js")]', '//[PlaywrightTest("tracing.spec.ts", "should collect trace with resources, but no js")]'),
    @(' [PlaywrightTest("tracing.spec.ts", "should respect tracesDir and name")]', '//[PlaywrightTest("tracing.spec.ts", "should respect tracesDir and name")]'),
    @(' [PlaywrightTest("popup.spec.ts", "should inherit viewport size from browser context")]', '//[PlaywrightTest("popup.spec.ts", "should inherit viewport size from browser context")]'),
    @(' [PlaywrightTest("page-wait-for-selector-1.spec.ts", "should report logs while waiting for visible")]', '//[PlaywrightTest("page-wait-for-selector-1.spec.ts", "should report logs while waiting for visible")]'),
    @(' [PlaywrightTest("page-wait-for-selector-1.spec.ts", "should report logs while waiting for hidden")]', '//[PlaywrightTest("page-wait-for-selector-1.spec.ts", "should report logs while waiting for hidden")]'),
    @(' [PlaywrightTest("page-wait-for-selector-1.spec.ts", "elementHandle.waitForSelector should throw on navigation")]', '//[PlaywrightTest("page-wait-for-selector-1.spec.ts", "elementHandle.waitForSelector should throw on navigation")]'),

# Expose Functions (https://github.com/Kaliiiiiiiiii-Vinyzu/patchright/issues/144)
    @(' [PlaywrightTest("browsercontext-expose-function.spec.ts", "should be callable from-inside addInitScript")]', '//[PlaywrightTest("browsercontext-expose-function.spec.ts", "should be callable from-inside addInitScript")]'),

# Atomic Checks (https://github.com/Kaliiiiiiiiii-Vinyzu/patchright/issues/145)
    @(' [PlaywrightTest("elementhandle-convenience.spec.ts", "innerHTML should be atomic")]', '//[PlaywrightTest("elementhandle-convenience.spec.ts", "innerHTML should be atomic")]'),
    @(' [PlaywrightTest("elementhandle-convenience.spec.ts", "innerText should be atomic")]', '//[PlaywrightTest("elementhandle-convenience.spec.ts", "innerText should be atomic")]'),
    @(' [PlaywrightTest("elementhandle-convenience.spec.ts", "getAttribute should be atomic")]', '//[PlaywrightTest("elementhandle-convenience.spec.ts", "getAttribute should be atomic")]'),
    @(' [PlaywrightTest("selector-register.spec.ts", "textContent should be atomic")]', '//[PlaywrightTest("selector-register.spec.ts", "textContent should be atomic")]')
)

Write-Host "`nPatchright .NET Test Script" -ForegroundColor Yellow
Write-Host "===========================`n" -ForegroundColor Yellow

# Step 1: Run build script with cleanup
Write-Host "Step 1: Running build script..." -ForegroundColor Cyan

$buildArgs = @{ Cleanup = $true; IsolatedContextDefault = $false }
if ($DriverVersion) {
    Write-Host "Using driver version: $DriverVersion" -ForegroundColor Cyan
    $buildArgs.DriverVersion = $DriverVersion
}
if ($PlaywrightVersion) {
    Write-Host "Using Playwright version: release-$PlaywrightVersion" -ForegroundColor Cyan
    $buildArgs.PlaywrightVersion = $PlaywrightVersion
}
& .\build.ps1 @buildArgs
if ($LASTEXITCODE -ne 0) {
    Write-Error "Build script failed"
    exit 1
}    
Write-Host "[OK] Build completed" -ForegroundColor Green

# Playwright .NET 1.65+: the tests are ports of the upstream tests and read their assets, snapshots and registry from
# .upstream/tests, a microsoft/playwright checkout at the commit in DRIVER_VERSION. Upstream gets it from
# `./build.sh --build-driver`, which Patchright skips (the driver comes from npm), so fetch only tests/ here.
$driverVersionFile = ".\playwright-dotnet\DRIVER_VERSION"
$testFilter = $null
if (Test-Path $driverVersionFile) {
    $upstreamCommit = (Get-Content $driverVersionFile -Raw).Trim()
    if ($upstreamCommit -notmatch '^[0-9a-f]{40}$') {
        Write-Error "DRIVER_VERSION must hold a microsoft/playwright commit, got '$upstreamCommit'"
        exit 1
    }

    Write-Host "`nFetching upstream tests (microsoft/playwright@$upstreamCommit)..." -ForegroundColor Cyan
    $upstreamDir = ".\playwright-dotnet\.upstream"
    if (-not (Test-Path (Join-Path $upstreamDir ".git"))) {
        git clone --filter=blob:none --no-checkout --quiet https://github.com/microsoft/playwright.git $upstreamDir
        if ($LASTEXITCODE -ne 0) { Write-Error "Failed to clone microsoft/playwright"; exit 1 }
    }
    git -C $upstreamDir sparse-checkout set tests
    git -C $upstreamDir -c advice.detachedHead=false checkout --quiet $upstreamCommit
    if ($LASTEXITCODE -ne 0) { Write-Error "Failed to check out microsoft/playwright@$upstreamCommit"; exit 1 }
    Write-Host "[OK] Upstream tests ready" -ForegroundColor Green

    # The ported tests carry the upstream registry identifier as TestCategory (e.g. [UpstreamTest("PA-018 ...")]).
    # Patchright fixmes upstream tests that conflict with its stealth patches by that same identifier in
    # utils/modify_tests.ts, so exclude the same tests, taken from the Patchright release of the bundled driver.
    $patchrightVersion = (Get-Content ".\playwright-dotnet\PATCHRIGHT_DRIVER_VERSION" -Raw).Trim()
    $modifyTestsUrl = "https://raw.githubusercontent.com/Kaliiiiiiiiii-Vinyzu/patchright/v$patchrightVersion/utils/modify_tests.ts"
    Write-Host "`nReading Patchright test fixmes from $modifyTestsUrl..." -ForegroundColor Cyan
    try {
        $modifyTests = (Invoke-WebRequest -Uri $modifyTestsUrl -UseBasicParsing).Content
    }
    catch {
        Write-Error "Failed to download Patchright's modify_tests.ts for v${patchrightVersion}: $_"
        exit 1
    }

    $fixmesStart = $modifyTests.IndexOf("const FIXMES")
    $fixmesEnd = $modifyTests.IndexOf("const fixmeById")
    $fileFixmesStart = $modifyTests.IndexOf("const FIXME_FILES")
    if ($fixmesStart -lt 0 -or $fixmesEnd -le $fixmesStart -or $fileFixmesStart -lt 0) {
        Write-Error "Unexpected modify_tests.ts layout: FIXMES / FIXME_FILES not found. Update test.ps1."
        exit 1
    }

    $fixmeIds = [regex]::Matches($modifyTests.Substring($fixmesStart, $fixmesEnd - $fixmesStart), '"([A-Z]{2}-(?:[A-Z]{2,3}-)?\d{3})"') |
        ForEach-Object { $_.Groups[1].Value } | Sort-Object -Unique

    # Whole files, e.g. "tests/page/page-event-console.spec.ts" -> the PageEventConsoleTests class.
    $fileFixmesBlock = $modifyTests.Substring($fileFixmesStart, $modifyTests.IndexOf("};", $fileFixmesStart) - $fileFixmesStart)
    $fixmeClasses = [regex]::Matches($fileFixmesBlock, '"tests/[^"]*?([^/"]+)\.spec\.ts"') | ForEach-Object {
        (($_.Groups[1].Value -split '-') | ForEach-Object { $_.Substring(0, 1).ToUpperInvariant() + $_.Substring(1) }) -join '' | ForEach-Object { "${_}Tests" }
    }

    if ($fixmeIds.Count -eq 0) {
        Write-Error "No test identifiers found in Patchright's modify_tests.ts. Update test.ps1."
        exit 1
    }

    $testFilter = (@($fixmeIds | ForEach-Object { "TestCategory!=$_" }) + @($fixmeClasses | ForEach-Object { "FullyQualifiedName!~.$_." })) -join '&'
    Write-Host "[OK] Excluding $($fixmeIds.Count) Patchright fixme tests and $(@($fixmeClasses).Count) test classes ($($fixmeClasses -join ', '))" -ForegroundColor Green

    # .NET-only tests (src/Playwright.Tests/DotNet) are not in Patchright's modify_tests.ts. These wait for console
    # events, which Patchright disables (Console.enable leak), so they can only time out. The two "WhileDriverIsSending
    # Events" tests are worse: they start an endless console.log flood and leave the browser running when they time
    # out, which exhausted the memory of the CI runner and crashed the whole run.
    $consoleDotNetTests = @(
        'PlaywrightDisposeTests.ShouldDisposeWhileDriverIsSendingEvents',
        'PlaywrightDisposeTests.ShouldDisposeFromEventHandlerWhileDriverIsSendingEvents',
        'ThreadingModelTests.EventHandlersRunOnTheDispatcherThread',
        'ThreadingModelTests.EventHandlersDoNotSeeTheAsyncLocalValuesOfTheCallerOfCreateAsync',
        'ThreadingModelTests.AwaitingInsideAnEventHandlerResumesOffTheDispatcherThread',
        'ThreadingModelTests.BlockingInAnEventHandlerStallsTheConnection',
        'ThreadingModelTests.RunAndWaitForActionRunsOffTheDispatcherThread',
        'ThreadingModelTests.ToPassCallbackRunsOffTheDispatcherThread',
        'ThreadingModelTests.RemovedHandlerIsNotCalledForEventsThatAreAlreadyQueued',
        'ThreadingModelTests.HandlersAddedAndRemovedFromManyThreadsAreAllKept',
        'ThreadingModelTests.RunAndWaitForActionThatThrowsAfterTheEventDoesNotBreakTheConnection',
        'ThreadingModelTests.ThrowingInAnEventHandlerClosesTheConnection'
    )
    $testFilter += '&' + (($consoleDotNetTests | ForEach-Object { "FullyQualifiedName!=Microsoft.Playwright.Tests.DotNet.$_" }) -join '&')
    Write-Host "[OK] Excluding $($consoleDotNetTests.Count) .NET-only tests that need console events" -ForegroundColor Green

    # Upstream tests that Patchright rewrites in the WORKAROUNDS of modify_tests.ts instead of fixmeing them. The rewrites
    # are TypeScript and are not ported to the C# tests, so exclude the tests.
    $rewrittenTests = @(
        'CK-054', # waits for a console message; Patchright reads a window flag instead
        'CL-083', # collects mouse events through console.log; Patchright collects them in window.entries instead
        'PO-023'  # init scripts reach an in-process popup only once it loads; Patchright waits for the popup to load
    )
    $testFilter += '&' + (($rewrittenTests | ForEach-Object { "TestCategory!=$_" }) -join '&')
    Write-Host "[OK] Excluding $($rewrittenTests.Count) tests that Patchright rewrites ($($rewrittenTests -join ', '))" -ForegroundColor Green

    # Upstream tests that Patchright's own CI never runs (it runs the library tests with PWTEST_MODE=driver, and these
    # skip any mode other than 'default'), and that fail because of a Patchright driver difference.
    $untestedByPatchright = @(
        'MC-011' # Patchright's binding wrapper (driver_patches/pageBindingPatch.ts) has no 'binding "x" has been removed' error
    )
    $testFilter += '&' + (($untestedByPatchright | ForEach-Object { "TestCategory!=$_" }) -join '&')
    Write-Host "[OK] Excluding $($untestedByPatchright.Count) tests that Patchright does not run ($($untestedByPatchright -join ', '))" -ForegroundColor Green

    # tests/config/remote-server-impl.js (launchServer, multiclient, signals tests) runs require('playwright-core') from
    # .upstream/tests. Upstream resolves it from its workspace; here only tests/ is checked out. Patchright runs these
    # tests against its patched core, so make the bundled patchright-core resolvable under that name.
    $driverPackageDir = ".\playwright-dotnet\src\Playwright\.drivers\package"
    $upstreamCoreDir = Join-Path $upstreamDir "node_modules\playwright-core"
    if (-not (Test-Path (Join-Path $driverPackageDir "package.json"))) {
        Write-Error "Driver package not found at $driverPackageDir"
        exit 1
    }
    if (Test-Path $upstreamCoreDir) {
        Remove-Item -Path $upstreamCoreDir -Recurse -Force
    }
    New-Item -ItemType Directory -Path (Split-Path $upstreamCoreDir) -Force | Out-Null
    Copy-Item -Path $driverPackageDir -Destination $upstreamCoreDir -Recurse
    Write-Host "[OK] patchright-core available as playwright-core for the upstream test helpers" -ForegroundColor Green
}

# Step 2: Apply replacements to test files
# Only for the hand-written tests of Playwright .NET <= 1.64. The 1.65+ tests are ports of the upstream tests and follow
# Patchright's modify_tests.ts (the filter above). Patchright runs them without the about:blank rewrites, which on 1.65+
# turn same-origin popups into cross-origin pages and break the tests that read them (PO-020, PO-025, PO-028, BC-067...).
Write-Host "`nStep 2: Applying test file modifications..." -ForegroundColor Cyan
$testDir = ".\playwright-dotnet\src\Playwright.Tests"
$csFiles = if ($testFilter) { @() } else { Get-ChildItem -Path $testDir -Filter "*.cs" -Recurse }

$totalReplacements = 0
foreach ($file in $csFiles) {
    $content = Get-Content -Path $file.FullName -Raw -Encoding UTF8
    $originalContent = $content
    $fileReplacements = 0
    
    foreach ($pair in $replacements) {
        $find = $pair[0]
        $replace = $pair[1]
        if ($content -cmatch [regex]::Escape($find)) {
            $content = $content -creplace [regex]::Escape($find), $replace
            $fileReplacements++
        }
    }
    
    if ($content -ne $originalContent) {
        Set-Content -Path $file.FullName -Value $content -Encoding UTF8 -NoNewline
        Write-Host "  Modified: $($file.Name) ($($fileReplacements) replacements)" -ForegroundColor Gray
        $totalReplacements += $fileReplacements
    }
}

Write-Host "[OK] Applied $totalReplacements replacements across $($csFiles.Count) files" -ForegroundColor Green

# Step 3: Install Playwright browsers
Write-Host "`nStep 3: Installing Playwright browsers..." -ForegroundColor Cyan
Push-Location ".\playwright-dotnet"
try {
    & .\src\Playwright\bin\Release\netstandard2.0\playwright.ps1 install
    if ($LASTEXITCODE -ne 0) {
        Write-Error "Failed to install Playwright browsers"
        exit 1
    }
    Write-Host "[OK] Playwright browsers installed" -ForegroundColor Green
}
finally {
    Pop-Location
}

# Step 4: Run tests
Write-Host "`nStep 4: Running tests..." -ForegroundColor Cyan
Push-Location ".\playwright-dotnet"
try {
    git submodule update --init --recursive
    $testArgs = @("-f", "net8.0", ".\src\Playwright.Tests\Playwright.Tests.csproj", "--logger:console;verbosity=normal")
    if ($testFilter) {
        $testArgs += @("--filter", $testFilter)
    }
    dotnet test @testArgs
    $testExitCode = $LASTEXITCODE
    
    if ($testExitCode -eq 0) {
        Write-Host "[OK] All tests passed" -ForegroundColor Green
    }
    else {
        Write-Host "[WARN] Tests completed with failures (exit code: $testExitCode)" -ForegroundColor Yellow
    }
}
finally {
    Pop-Location
}

Write-Host "`n===========================`n" -ForegroundColor Yellow
Write-Host "Test workflow completed!" -ForegroundColor Green
Write-Host ""

exit $testExitCode
