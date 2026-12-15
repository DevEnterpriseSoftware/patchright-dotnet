#!/usr/bin/dotnet run
#:package Microsoft.CodeAnalysis.CSharp@5.6.0

// =================================================================================================
// Patchright .NET Patcher
// =================================================================================================
//
// This patcher applies the following categories of modifications:
//
// 1. METADATA PATCHES: Update NuGet package info (project files, version props, README)
// 2. DRIVER PATCHES: Point to Patchright's modified Chromium driver instead of standard Playwright
// 3. SCRIPT INJECTION PATCHES: Remove sourceURL comments that reveal automation
// 4. ISOLATED CONTEXT PATCHES: Add parameter to control JavaScript context isolation
// 5. ROUTE INJECTION PATCHES: Install routes to intercept and mark init-script document requests (<= 1.64 only)
// 6. FOCUS CONTROL PATCHES: Add browser launch options for focus behavior control
//
// Two source layouts are supported:
// - Playwright .NET <= 1.64: hand-written client in src/Playwright/Core, requests built as dictionaries.
// - Playwright .NET 1.65+:   line-by-line port of the JS client in src/Playwright/Impl with generated, typed protocol
//                            channels. New protocol fields are added to the generated params classes and validators,
//                            following the patchright-nodejs client patches. Route injection is done by the driver.
//
// =================================================================================================

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

Console.WriteLine();
Console.WriteLine($"--- Patching Playwright .NET to create Patchright ---");
Console.WriteLine();

const string playwrightPath = "playwright-dotnet";
var isolatedContextDefaultValue = args.Length > 0 ? bool.Parse(args[0]) : true;
var driverVersion = args.Length > 1 ? args[1] : null;
var packageVersion = args.Length > 2 ? args[2] : null;

if (!Directory.Exists(playwrightPath))
{
  Console.WriteLine($"Path to Playwright source '{playwrightPath}' not found, provide the path or run `git clone https://github.com/microsoft/playwright-dotnet.git` in this directory first.");
  Environment.ExitCode = 1;
  return;
}

// The upstream Playwright version, read before Version.props is patched. Used as the driver version when none is given.
var upstreamVersion = XDocument.Load(Path.Combine(playwrightPath, "src", "Common", "Version.props"))
  .Descendants("AssemblyVersion").FirstOrDefault()?.Value;

////////////////////////////////////////////////////////////////////////

// Playwright .NET <= 1.64 has the hand-written client in src/Playwright/Core. 1.65+ replaced it with a line-by-line port of
// the JavaScript client in src/Playwright/Impl that talks to the driver through generated, typed protocol channels.
var legacyLayout = File.Exists(Path.Combine(playwrightPath, "src", "Playwright", "Core", "Page.cs"));
Console.WriteLine(legacyLayout ? "Detected the legacy Playwright .NET layout (src/Playwright/Core)." : "Detected the Playwright .NET 1.65+ layout (src/Playwright/Impl).");
Console.WriteLine();

try
{
  DisablePackageValidation();
  PatchProjectFile();
  PatchTargetsFile();
  PatchVersionPropsFile();
  ReplaceReadmeFile();
  PatchDriverDownloader();

  if (legacyLayout)
  {
    PatchScriptsHelper();
    PatchWorker();
    PatchJSHandle();
    PatchFrame();
    PatchLocator();
    PatchPage();
    PatchBrowserContext();
    PatchRouteInitScriptFallback();
    PatchClock();
    PatchTracing();
    PatchOptionsClasses();
    PatchBrowser();
    PatchBrowserType();
  }
  else
  {
    // Mirrors the client patches of patchright-nodejs (client_patches/*.ts), which Impl/ ports line by line.
    // Route injection (InstallInjectRoute / patchrightInitScript) and the Clock/Tracing hooks are gone: since
    // Patchright 1.65 the driver injects init scripts itself and no longer accepts the patchrightInitScript marker.
    PatchClientHelperSourceUrl();
    PatchProtocolIsolatedContext();
    PatchProtocolFocusControl();
    PatchImplIsolatedContext();
    PatchOptionsClasses();
    PatchImplFocusControl();
    PatchImplDialogAutoHandling();
  }
}
catch (Exception ex)
{
  Console.ForegroundColor = ConsoleColor.Red;
  Console.WriteLine(ex);
  Console.ResetColor();

  // Fail the run so build.ps1 stops instead of packaging a partially patched (or unpatched) build.
  Environment.ExitCode = 1;
}

////////////////////////////////////////////////////////////////////////

// Update the project file details for the Patchright NuGet package.
// This changes the package identity so users install "Patchright" instead of "Microsoft.Playwright".
void PatchProjectFile()
{
  var playwrightProjectPath = Path.Combine(playwrightPath, "src", "Playwright", "Playwright.csproj");

  Console.WriteLine($"Patching project file: {playwrightProjectPath}");

  var doc = XDocument.Load(playwrightProjectPath);

  // Disable treating warnings as errors because our patched methods don't have XML documentation
  // for the new parameters we add (like isolatedContext) including some minor layout changes.
  // TODO: Consider adding proper XML documentation to patched methods to re-enable this.
  doc.Descendants("TreatWarningsAsErrors").FirstOrDefault()?.Value = "false";

  // Update package metadata.
  doc.Descendants("Title").FirstOrDefault()?.Value = "Patchright";
  doc.Descendants("PackageId").FirstOrDefault()?.Value = "Patchright";
  doc.Descendants("Summary").FirstOrDefault()?.Value = "The .NET port of Playwright patched with Patchright, used to automate Chromium with a single API.";
  doc.Descendants("Description").FirstOrDefault()?.Value = "Undetected .NET version of the Playwright testing and automation library.";
  doc.Descendants("Authors").FirstOrDefault()?.Value = "Microsoft Corporation, patched by Werner van Deventer";
  doc.Descendants("RepositoryUrl").FirstOrDefault()?.Value = "https://github.com/DevEnterpriseSoftware/patchright-dotnet.git";

  if (!string.IsNullOrWhiteSpace(packageVersion))
  {
    doc.Descendants("ReleaseVersion").FirstOrDefault()?.Value = packageVersion;
  }

  // Use specific writer settings to avoid BOM and control new lines for better diffs.
  using var writer = XmlWriter.Create(playwrightProjectPath, new XmlWriterSettings
  {
    Encoding = new UTF8Encoding(false),
    Indent = true,
    NewLineChars = "\n",
    NewLineHandling = NewLineHandling.Replace
  });

  doc.Save(writer);
}

// Update the targets file to replace Nuget package ID Microsoft.Playwright with Patchright.
void PatchTargetsFile()
{
  var targetFilePath = Path.Combine(playwrightPath, "src", "Playwright", "build", "Microsoft.Playwright.targets");

  Console.WriteLine($"Patching Targets file: {targetFilePath}");

  var content = File.ReadAllText(targetFilePath)
      .Replace("<NuGetPackageId>Microsoft.Playwright</NuGetPackageId>", "<NuGetPackageId>Patchright</NuGetPackageId>");

  var newTargetFilePath = Path.Combine(playwrightPath, "src", "Playwright", "build", "Patchright.targets");
  File.WriteAllText(newTargetFilePath, content);
}

// Update the version properties file details for the Patchright NuGet package.
void PatchVersionPropsFile()
{
  var playwrightVersionPropsPath = Path.Combine(playwrightPath, "src", "Common", "Version.props");

  Console.WriteLine($"Patching Version Props file: {playwrightVersionPropsPath}");

  var doc = XDocument.Load(playwrightVersionPropsPath);

  // Update package metadata.
  doc.Descendants("Authors").FirstOrDefault()?.Value = "Microsoft Corporation, patched by Werner van Deventer";
  doc.Descendants("Owners").FirstOrDefault()?.Value = "DevEnterprise Software";
  doc.Descendants("PackageTags").FirstOrDefault()?.Value = "patchright,undetected,headless,chrome,playwright";
  doc.Descendants("PackageProjectUrl").FirstOrDefault()?.Value = "https://github.com/DevEnterpriseSoftware/patchright-dotnet";
  doc.Descendants("RepositoryUrl").FirstOrDefault()?.Value = "https://github.com/DevEnterpriseSoftware/patchright-dotnet.git";
  doc.Descendants("PackageLicenseExpression").FirstOrDefault()?.Value = "Apache-2.0";

  if (!string.IsNullOrWhiteSpace(driverVersion))
  {
    doc.Descendants("DriverVersion").FirstOrDefault()?.Value = driverVersion;
  }

  if (!string.IsNullOrWhiteSpace(packageVersion))
  {
    doc.Descendants("AssemblyVersion").FirstOrDefault()?.Value = packageVersion;
  }

  // Use specific writer settings to avoid BOM and control new lines for better diffs.
  using var writer = XmlWriter.Create(playwrightVersionPropsPath, new XmlWriterSettings
  {
    Encoding = new UTF8Encoding(false),
    Indent = true,
    NewLineChars = "\n",
    NewLineHandling = NewLineHandling.Replace
  });

  doc.Save(writer);
}

void ReplaceReadmeFile()
{
  var playwrightReadmeFilePath = Path.Combine(playwrightPath, "README.md");

  Console.WriteLine($"Replacing README file: {playwrightReadmeFilePath}");

  File.Copy("README.md", playwrightReadmeFilePath, overwrite: true);

  var readmeContent = File.ReadAllText(playwrightReadmeFilePath);

  // Extract H1 content and convert to markdown.
  var h1Match = Regex.Match(readmeContent, @"<h1[^>]*>(.*?)</h1>", RegexOptions.Singleline);
  if (h1Match.Success)
  {
    var h1Content = h1Match.Groups[1].Value.Trim();
    readmeContent = Regex.Replace(readmeContent, @"<h1[^>]*>.*?</h1>", $"# {h1Content}", RegexOptions.Singleline);
  }

  // Remove P tags and their contents (badges, etc.)
  readmeContent = Regex.Replace(readmeContent, @"<p[^>]*>.*?</p>", "", RegexOptions.Singleline);

  File.WriteAllText(playwrightReadmeFilePath, readmeContent);
}

// Disable package validation in all project files so that builds work with the new PackageId value.
void DisablePackageValidation()
{
  foreach (var projectFile in Directory.EnumerateFiles(playwrightPath, "*.csproj", SearchOption.AllDirectories))
  {
    var doc = XDocument.Load(projectFile);
    var element = doc.Descendants("EnablePackageValidation").FirstOrDefault(e => e.Value == "true");
    if (element is not null)
    {
      Console.WriteLine($"Disabling EnablePackageValidation in project file: {projectFile}");
      element.Value = "false";

      // Use specific writer settings to avoid BOM and control new lines for better diffs.
      using var writer = XmlWriter.Create(projectFile, new XmlWriterSettings
      {
        Encoding = new UTF8Encoding(false),
        Indent = true,
        NewLineChars = "\n",
        NewLineHandling = NewLineHandling.Replace
      });

      doc.Save(writer);
    }
  }
}

// Point the driver package download at patchright-core on npm instead of playwright-core.
// Playwright <= 1.62 downloads the tarball from a hard-coded registry URL; 1.63+ uses `npm pack`
// with a package spec and then opens the produced .tgz by name, so both of those need replacing.
void PatchDriverDownloader()
{
  var driverDownloaderPath = Path.Combine(playwrightPath, "src", "tools", "Playwright.Tooling", "DriverDownloader.cs");

  if (!File.Exists(driverDownloaderPath))
  {
    // Playwright 1.66+ removed the Tooling project and builds the driver from a microsoft/playwright checkout instead.
    PatchBuildDriverScript();
    return;
  }

  Console.WriteLine($"Patching DriverDownloader file: {driverDownloaderPath}");

  // Playwright <= 1.62: direct registry download.
  const string OldUrl = "https://registry.npmjs.org/playwright-core/-/playwright-core-{DriverVersion}.tgz";
  const string NewUrl = "https://registry.npmjs.org/patchright-core/-/patchright-core-{DriverVersion}.tgz";

  // Playwright 1.63+: `npm pack playwright-core@{DriverVersion}`.
  const string OldPackageSpec = "\"playwright-core@{DriverVersion}\"";
  const string NewPackageSpec = "\"patchright-core@{DriverVersion}\"";
  const string OldTarballName = "\"playwright-core-{DriverVersion}.tgz\"";
  const string NewTarballName = "\"patchright-core-{DriverVersion}.tgz\"";

  var content = File.ReadAllText(driverDownloaderPath);

  if (content.Contains(OldUrl, StringComparison.Ordinal))
  {
    content = content.Replace(OldUrl, NewUrl, StringComparison.Ordinal);
  }
  else if (content.Contains(OldPackageSpec, StringComparison.Ordinal))
  {
    if (!content.Contains(OldTarballName, StringComparison.Ordinal))
    {
      throw new InvalidOperationException($"Found the npm pack package spec but not the expected tarball name {OldTarballName} in {driverDownloaderPath}.");
    }

    content = content
      .Replace(OldPackageSpec, NewPackageSpec, StringComparison.Ordinal)
      .Replace(OldTarballName, NewTarballName, StringComparison.Ordinal)
      .Replace("Extracted playwright-core {DriverVersion}", "Extracted patchright-core {DriverVersion}", StringComparison.Ordinal);
  }
  else
  {
    throw new InvalidOperationException($"No known playwright-core driver download pattern was found in {driverDownloaderPath}. Playwright has probably changed how it fetches the driver.");
  }

  if (content.Contains("playwright-core-{DriverVersion}", StringComparison.Ordinal) || content.Contains("playwright-core@{DriverVersion}", StringComparison.Ordinal))
  {
    throw new InvalidOperationException($"DriverDownloader still references playwright-core after patching: {driverDownloaderPath}.");
  }

  File.WriteAllText(driverDownloaderPath, content);
}

// Playwright 1.66+: utils/build_driver.js clones microsoft/playwright at the commit in DRIVER_VERSION, builds it and
// packs playwright-core into src/Playwright/.drivers/package. Patchright ships the published patchright-core npm
// package instead, so skip the clone and build, `npm pack patchright-core@<version>` and keep the Node.js downloads.
void PatchBuildDriverScript()
{
  var buildDriverPath = Path.Combine(playwrightPath, "utils", "build_driver.js");

  // DRIVER_VERSION stays untouched: the 1.66+ test fixtures read .upstream/tests at that microsoft/playwright commit.
  // The patched script reads the patchright-core version from its own file instead.
  var driverVersionFilePath = Path.Combine(playwrightPath, "PATCHRIGHT_DRIVER_VERSION");

  Console.WriteLine($"Patching driver build script: {buildDriverPath}");

  if (!File.Exists(buildDriverPath))
  {
    throw new InvalidOperationException($"Neither DriverDownloader.cs nor {buildDriverPath} was found. Playwright has probably changed how it fetches the driver.");
  }

  var version = string.IsNullOrWhiteSpace(driverVersion) ? upstreamVersion : driverVersion;
  if (string.IsNullOrWhiteSpace(version) || !Regex.IsMatch(version, @"^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$"))
  {
    throw new InvalidOperationException($"Could not determine a valid patchright-core driver version (got '{version}'). Pass -DriverVersion.");
  }

  const string DriverVersionPathLine = "const driverVersionPath = path.join(basePath, 'DRIVER_VERSION');";
  const string DriverVersionCheck = "if (!/^[0-9a-f]{40}$/.test(driverVersion))";
  const string CheckoutCall = "  await checkoutUpstream(driverVersion);\n";
  const string BuildCall = "buildPlaywrightPackage(driversDirectory, driverVersion),";
  const string DownloadFunctionAnchor = "async function download(url, destination) {";

  var content = File.ReadAllText(buildDriverPath).ReplaceLineEndings("\n");

  foreach (var expected in new[] { DriverVersionPathLine, DriverVersionCheck, CheckoutCall, BuildCall, DownloadFunctionAnchor })
  {
    if (!content.Contains(expected, StringComparison.Ordinal))
    {
      throw new InvalidOperationException($"Expected snippet '{expected.Trim()}' not found in {buildDriverPath}. Playwright has probably changed how it builds the driver.");
    }
  }

  const string PatchrightPackageFunction = """
    // Patchright: the driver is the published patchright-core npm package, not a build of microsoft/playwright.
    async function downloadPatchrightPackage(driversDirectory, driverVersion) {
      await npm(driversDirectory, ['pack', `patchright-core@${driverVersion}`], { npm_config_pack_destination: driversDirectory });
      const tgzs = fs.readdirSync(driversDirectory).filter(name => /^patchright-core-.*\.tgz$/.test(name));
      if (tgzs.length !== 1)
        throw new Error(`npm pack did not produce one patchright-core-*.tgz in ${driversDirectory}`);
      await untar(driversDirectory, tgzs[0]);
      fs.rmSync(path.join(driversDirectory, tgzs[0]));
      console.log(`Extracted patchright-core ${driverVersion}`);
    }


    """;

  content = content
    .Replace(DriverVersionPathLine, "const driverVersionPath = path.join(basePath, 'PATCHRIGHT_DRIVER_VERSION');", StringComparison.Ordinal)
    .Replace(DriverVersionCheck, "if (!/^[0-9]+\\.[0-9]+\\.[0-9]+(-[0-9A-Za-z.-]+)?$/.test(driverVersion))", StringComparison.Ordinal)
    .Replace(CheckoutCall, "", StringComparison.Ordinal)
    .Replace(BuildCall, "downloadPatchrightPackage(driversDirectory, driverVersion),", StringComparison.Ordinal)
    .Replace(DownloadFunctionAnchor, PatchrightPackageFunction.ReplaceLineEndings("\n") + DownloadFunctionAnchor, StringComparison.Ordinal);

  File.WriteAllText(buildDriverPath, content);

  File.WriteAllText(driverVersionFilePath, version + "\n");
}

// Remove sourceURL from being appended to any scripts.
void PatchScriptsHelper()
{
  var scriptsHelperPath = Path.Combine(playwrightPath, "src", "Playwright", "Core", "ScriptsHelper.cs");
  var scriptsHelperCode = File.ReadAllText(scriptsHelperPath);

  Console.WriteLine($"Patching ScriptsHelper file: {scriptsHelperPath}");

  var tree = CSharpSyntaxTree.ParseText(scriptsHelperCode);
  var root = tree.GetRoot();
  var lineEndingStyle = DetectLineEndingStyle(root);
  var addSourceUrlMethod = root.GetMethods("AddSourceUrlToScript").First();

  var originalBody = addSourceUrlMethod.Body!;

  var newReturnStatement = SyntaxFactory.ParseStatement("return source;")
    .WithLeadingTrivia(originalBody.Statements[0].GetLeadingTrivia())
    .WithTrailingTrivia(lineEndingStyle);

  var newAddSourceUrlBody = SyntaxFactory.Block(
    SyntaxFactory.SingletonList(newReturnStatement))
    .WithOpenBraceToken(originalBody.OpenBraceToken)
    .WithCloseBraceToken(originalBody.CloseBraceToken);

  root = root.ReplaceNode(addSourceUrlMethod, addSourceUrlMethod.WithBody(newAddSourceUrlBody));

  File.WriteAllText(scriptsHelperPath, root.ToFullString());
}

// Add isolatedContext parameter to Frame methods.
void PatchWorker()
{
  var methodNamesToPatch = new[] { "EvaluateAsync", "EvaluateHandleAsync" };

  var workerPath = Path.Combine(playwrightPath, "src", "Playwright", "Core", "Worker.cs");
  var workerCode = File.ReadAllText(workerPath);

  Console.WriteLine($"Patching Worker file: {workerPath}");

  File.WriteAllText(workerPath, AddIsolatedContextToMethods(workerCode, "Worker", isolatedContextDefaultValue, methodNamesToPatch));

  var workerGeneratedInterfacePath = Path.Combine(playwrightPath, "src", "Playwright", "API", "Generated", "IWorker.cs");
  var workerGeneratedInterfaceCode = File.ReadAllText(workerGeneratedInterfacePath);

  Console.WriteLine($"Patching generated IWorker file: {workerGeneratedInterfacePath}");

  File.WriteAllText(workerGeneratedInterfacePath, AddIsolatedContextToMethods(workerGeneratedInterfaceCode, "IWorker", isolatedContextDefaultValue, methodNamesToPatch));
}

// Add isolatedContext parameter to JSHandle methods.
void PatchJSHandle()
{
  var methodNamesToPatch = new[] { "EvaluateAsync", "EvaluateHandleAsync" };

  var jsHandlePath = Path.Combine(playwrightPath, "src", "Playwright", "Core", "JSHandle.cs");
  var jsHandleCode = File.ReadAllText(jsHandlePath);

  Console.WriteLine($"Patching JSHandle file: {jsHandlePath}");

  File.WriteAllText(jsHandlePath, AddIsolatedContextToMethods(jsHandleCode, "JSHandle", isolatedContextDefaultValue, methodNamesToPatch));

  var jsHandleGeneratedInterfacePath = Path.Combine(playwrightPath, "src", "Playwright", "API", "Generated", "IJSHandle.cs");
  var jsHandleGeneratedInterfaceCode = File.ReadAllText(jsHandleGeneratedInterfacePath);

  Console.WriteLine($"Patching generated IJSHandle file: {jsHandleGeneratedInterfacePath}");

  File.WriteAllText(jsHandleGeneratedInterfacePath, AddIsolatedContextToMethods(jsHandleGeneratedInterfaceCode, "IJSHandle", isolatedContextDefaultValue, methodNamesToPatch));

  var jsHandleSupplementsInterfacePath = Path.Combine(playwrightPath, "src", "Playwright", "API", "Supplements", "IJSHandle.cs");
  var jsHandleSupplementsInterfaceCode = File.ReadAllText(jsHandleSupplementsInterfacePath);

  Console.WriteLine($"Patching supplements IJSHandle file: {jsHandleSupplementsInterfacePath}");

  var newJsHandleSupplementsInterfaceCode = AddIsolatedContextToMethods(jsHandleSupplementsInterfaceCode, "IJSHandle", isolatedContextDefaultValue, methodNamesToPatch);
  File.WriteAllText(jsHandleSupplementsInterfacePath, newJsHandleSupplementsInterfaceCode.Replace("EvaluateAsync{T}(string, object)", "EvaluateAsync{T}(string, object, bool)"));
}

// Add isolatedContext parameter to Frame methods.
void PatchFrame()
{
  // Playwright has a weird private methods with underscores that also needs to be patched.
  var methodNamesToPatch = new[] { "EvaluateAsync", "EvaluateHandleAsync", "EvalOnSelectorAsync", "EvalOnSelectorAllAsync", "_evalOnSelectorAsync", "_evalOnSelectorAllAsync" };

  var framePath = Path.Combine(playwrightPath, "src", "Playwright", "Core", "Frame.cs");
  var frameCode = File.ReadAllText(framePath);

  Console.WriteLine($"Patching Frame file: {framePath}");

  File.WriteAllText(framePath, AddIsolatedContextToMethods(frameCode, "Frame", isolatedContextDefaultValue, methodNamesToPatch));

  var frameGeneratedInterfacePath = Path.Combine(playwrightPath, "src", "Playwright", "API", "Generated", "IFrame.cs");
  var frameGeneratedInterfaceCode = File.ReadAllText(frameGeneratedInterfacePath);

  Console.WriteLine($"Patching generated IFrame file: {frameGeneratedInterfacePath}");

  File.WriteAllText(frameGeneratedInterfacePath, AddIsolatedContextToMethods(frameGeneratedInterfaceCode, "IFrame", isolatedContextDefaultValue, methodNamesToPatch));

  var frameSupplementsInterfacePath = Path.Combine(playwrightPath, "src", "Playwright", "API", "Supplements", "IFrame.cs");
  var frameSupplementsInterfaceCode = File.ReadAllText(frameSupplementsInterfacePath);

  Console.WriteLine($"Patching supplements IFrame file: {frameSupplementsInterfacePath}");

  File.WriteAllText(frameSupplementsInterfacePath, AddIsolatedContextToMethods(frameSupplementsInterfaceCode, "IFrame", isolatedContextDefaultValue, methodNamesToPatch));
}

// Add isolatedContext parameter to Locator methods.
void PatchLocator()
{
  var methodNamesToPatch = new[] { "EvaluateAsync", "EvaluateHandleAsync", "EvaluateAllAsync" };

  var locatorPath = Path.Combine(playwrightPath, "src", "Playwright", "Core", "Locator.cs");
  var locatorCode = File.ReadAllText(locatorPath);

  Console.WriteLine($"Patching Locator file: {locatorPath}");

  File.WriteAllText(locatorPath, AddIsolatedContextToMethods(locatorCode, "Locator", isolatedContextDefaultValue, methodNamesToPatch));

  var locatorGeneratedInterfacePath = Path.Combine(playwrightPath, "src", "Playwright", "API", "Generated", "ILocator.cs");
  var locatorGeneratedInterfaceCode = File.ReadAllText(locatorGeneratedInterfacePath);

  Console.WriteLine($"Patching generated ILocator file: {locatorGeneratedInterfacePath}");

  File.WriteAllText(locatorGeneratedInterfacePath, AddIsolatedContextToMethods(locatorGeneratedInterfaceCode, "ILocator", isolatedContextDefaultValue, methodNamesToPatch));

  var locatorSupplementsInterfacePath = Path.Combine(playwrightPath, "src", "Playwright", "API", "Supplements", "ILocator.cs");
  var locatorSupplementsInterfaceCode = File.ReadAllText(locatorSupplementsInterfacePath);

  Console.WriteLine($"Patching supplements ILocator file: {locatorSupplementsInterfacePath}");

  File.WriteAllText(locatorSupplementsInterfacePath, AddIsolatedContextToMethods(locatorSupplementsInterfaceCode, "ILocator", isolatedContextDefaultValue, methodNamesToPatch));
}

// Add isolatedContext parameter to Page methods.
void PatchPage()
{
  var methodNamesToPatch = new[] { "EvaluateAsync", "EvaluateHandleAsync", "EvalOnSelectorAsync", "EvalOnSelectorAllAsync" };

  var pagePath = Path.Combine(playwrightPath, "src", "Playwright", "Core", "Page.cs");
  var pageCode = File.ReadAllText(pagePath);

  Console.WriteLine($"Patching Page file: {pagePath}");

  File.WriteAllText(pagePath, AddIsolatedContextToMethods(pageCode, "Page", isolatedContextDefaultValue, methodNamesToPatch));

  // Read the code again after the isolated context changes have been applied.
  pageCode = File.ReadAllText(pagePath);

  var tree = CSharpSyntaxTree.ParseText(pageCode);
  var root = tree.GetRoot();
  var lineEndingStyle = DetectLineEndingStyle(root);
  var pageClass = root.GetClass("Page");
  var indentation = pageClass.Members.First().GetIndentation();

  var routeInjectingPropertyExists = pageClass.Members
    .OfType<PropertyDeclarationSyntax>()
    .Any(p => p.Identifier.Text == "RouteInjecting");

  if (!routeInjectingPropertyExists)
  {
    var routeInjectingProperty = SyntaxFactory.ParseMemberDeclaration("public bool RouteInjecting { get; private set; }");
    var injectRouteMethod = SyntaxFactory.ParseMemberDeclaration("""
          [MethodImpl(MethodImplOptions.NoInlining)]
          public async Task InstallInjectRouteAsync()
          {
              if (RouteInjecting || Context.RouteInjecting)
              {
                  return;
              }

              await RouteAsync("**/*", async route =>
              {
                  try
                  {
                      var request = route.Request;
                      if (request.ResourceType.Equals("document", StringComparison.OrdinalIgnoreCase) &&
                          request.Url.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                      {
                          await route.FallbackAsync(new RouteFallbackOptions { PatchrightInitScript = true }).ConfigureAwait(false);
                      }
                      else
                      {
                          await route.FallbackAsync().ConfigureAwait(false);
                      }
                  }
                  catch
                  {
                      await route.FallbackAsync().ConfigureAwait(false);
                  }
              }).ConfigureAwait(false);

              RouteInjecting = true;
          }
          """);

    root = root.ReplaceNode(pageClass, pageClass.AddMembers(
      routeInjectingProperty!.WithLeadingTrivia(indentation.Insert(0, lineEndingStyle)).WithTrailingTrivia(lineEndingStyle, lineEndingStyle),
      injectRouteMethod!.WithFullIndentation(indentation, lineEndingStyle).WithTrailingTrivia(lineEndingStyle)));

    // Get the class again from the new root.
    pageClass = root.GetClass("Page");

    // Add InstallInjectRouteAsync method to ExposeBindingAsync.
    var exposeBindingMethod = root.GetMethods("InnerExposeBindingAsync").First();
    var newExposeBindingMethod = PatchMethodWithInjectedStatement(exposeBindingMethod, "await InstallInjectRouteAsync().ConfigureAwait(false);", indentation, lineEndingStyle);

    root = root.ReplaceNode(pageClass, pageClass.ReplaceNode(exposeBindingMethod, newExposeBindingMethod));

    // Get the class again from the new root.
    pageClass = root.GetClass("Page");

    // Add InstallInjectRouteAsync method to AddInitScriptAsync.
    var addInitScriptMethod = root.GetMethods("AddInitScriptAsync").First();
    var newAddInitScripMethod = PatchMethodWithInjectedStatement(addInitScriptMethod, "await InstallInjectRouteAsync().ConfigureAwait(false);", indentation, lineEndingStyle);

    root = root.ReplaceNode(pageClass, pageClass.ReplaceNode(addInitScriptMethod, newAddInitScripMethod));

    File.WriteAllText(pagePath, root.ToFullString());
  }

  var pageGeneratedInterfacePath = Path.Combine(playwrightPath, "src", "Playwright", "API", "Generated", "IPage.cs");
  var pageGeneratedInterfaceCode = File.ReadAllText(pageGeneratedInterfacePath);

  Console.WriteLine($"Patching generated IPage file: {pageGeneratedInterfacePath}");

  File.WriteAllText(pageGeneratedInterfacePath, AddIsolatedContextToMethods(pageGeneratedInterfaceCode, "IPage", isolatedContextDefaultValue, methodNamesToPatch));

  var pageSupplementsInterfacePath = Path.Combine(playwrightPath, "src", "Playwright", "API", "Supplements", "IPage.cs");
  var pageSupplementsInterfaceCode = File.ReadAllText(pageSupplementsInterfacePath);

  Console.WriteLine($"Patching supplements IPage file: {pageSupplementsInterfacePath}");

  File.WriteAllText(pageSupplementsInterfacePath, AddIsolatedContextToMethods(pageSupplementsInterfaceCode, "IPage", isolatedContextDefaultValue, methodNamesToPatch));
}

// Add route injection to BrowserContext class and call from relevant methods.
void PatchBrowserContext()
{
  var browserContextPath = Path.Combine(playwrightPath, "src", "Playwright", "Core", "BrowserContext.cs");
  var browserContextCode = File.ReadAllText(browserContextPath);

  Console.WriteLine($"Patching BrowserContext file: {browserContextPath}");

  var tree = CSharpSyntaxTree.ParseText(browserContextCode);
  var root = tree.GetRoot();
  var lineEndingStyle = DetectLineEndingStyle(root);
  var browserContextClass = root.GetClass("BrowserContext");
  var indentation = browserContextClass.Members.First().GetIndentation();

  var routeInjectingPropertyExists = browserContextClass.Members
    .OfType<PropertyDeclarationSyntax>()
    .Any(p => p.Identifier.Text == "RouteInjecting");

  if (!routeInjectingPropertyExists)
  {
    var routeInjectingProperty = SyntaxFactory.ParseMemberDeclaration("public bool RouteInjecting { get; private set; }");
    var injectRouteMethod = SyntaxFactory.ParseMemberDeclaration("""
          [MethodImpl(MethodImplOptions.NoInlining)]
          public async Task InstallInjectRouteAsync()
          {
              if (RouteInjecting)
              {
                  return;
              }

              await RouteAsync("**/*", async route =>
              {
                  try
                  {
                      var request = route.Request;
                      if (request.ResourceType.Equals("document", StringComparison.OrdinalIgnoreCase) &&
                          request.Url.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                      {
                          await route.FallbackAsync(new RouteFallbackOptions { PatchrightInitScript = true }).ConfigureAwait(false);
                      }
                      else
                      {
                          await route.FallbackAsync().ConfigureAwait(false);
                      }
                  }
                  catch
                  {
                      await route.FallbackAsync().ConfigureAwait(false);
                  }
              }).ConfigureAwait(false);

              RouteInjecting = true;
          }
          """);

    root = root.ReplaceNode(browserContextClass, browserContextClass.AddMembers(
      routeInjectingProperty!.WithLeadingTrivia(indentation.Insert(0, lineEndingStyle)).WithTrailingTrivia(lineEndingStyle, lineEndingStyle),
      injectRouteMethod!.WithFullIndentation(indentation, lineEndingStyle).WithTrailingTrivia(lineEndingStyle)));

    // Get the class again from the new root.
    browserContextClass = root.GetClass("BrowserContext");

    // Add InstallInjectRouteAsync method to ExposeBindingAsync.
    var exposeBindingMethod = root.GetMethods("ExposeBindingAsync")
      .First(m => m.Modifiers.Any(mod => mod.IsKind(SyntaxKind.PrivateKeyword)));

    var newExposeBindingMethod = PatchMethodWithInjectedStatement(exposeBindingMethod, "await InstallInjectRouteAsync().ConfigureAwait(false);", indentation, lineEndingStyle);

    root = root.ReplaceNode(browserContextClass, browserContextClass.ReplaceNode(exposeBindingMethod, newExposeBindingMethod));

    // Get the class again from the new root.
    browserContextClass = root.GetClass("BrowserContext");

    // Add InstallInjectRouteAsync method to AddInitScriptAsync.
    var addInitScriptMethod = root.GetMethods("AddInitScriptAsync").First();
    var newAddInitScripMethod = PatchMethodWithInjectedStatement(addInitScriptMethod, "await InstallInjectRouteAsync().ConfigureAwait(false);", indentation, lineEndingStyle);

    root = root.ReplaceNode(browserContextClass, browserContextClass.ReplaceNode(addInitScriptMethod, newAddInitScripMethod));

    File.WriteAllText(browserContextPath, root.ToFullString());
  }
}

// Mark Patchright's init-script fallback requests so the patched driver strips the sentinel URL before proxy resolution.
void PatchRouteInitScriptFallback()
{
  var routeFallbackOptionsPath = Path.Combine(playwrightPath, "src", "Playwright", "API", "Generated", "Options", "RouteFallbackOptions.cs");
  var routeFallbackOptionsCode = File.ReadAllText(routeFallbackOptionsPath);

  Console.WriteLine($"Patching RouteFallbackOptions file: {routeFallbackOptionsPath}");

  File.WriteAllText(routeFallbackOptionsPath, AddPatchrightInitScriptToRouteFallbackOptions(routeFallbackOptionsCode));

  var requestPath = Path.Combine(playwrightPath, "src", "Playwright", "Core", "Request.cs");
  var requestCode = File.ReadAllText(requestPath);

  Console.WriteLine($"Patching Request file: {requestPath}");

  File.WriteAllText(requestPath, AddPatchrightInitScriptToFallbackOverrides(requestCode));

  var routePath = Path.Combine(playwrightPath, "src", "Playwright", "Core", "Route.cs");
  var routeCode = File.ReadAllText(routePath);

  Console.WriteLine($"Patching Route file: {routePath}");

  File.WriteAllText(routePath, AddPatchrightInitScriptToRouteContinueMessage(routeCode));

  var pagePath = Path.Combine(playwrightPath, "src", "Playwright", "Core", "Page.cs");
  var pageCode = File.ReadAllText(pagePath);

  Console.WriteLine($"Patching Page init-script fallback call: {pagePath}");

  File.WriteAllText(pagePath, UsePatchrightInitScriptFallbackOption(pageCode, "Page"));

  var browserContextPath = Path.Combine(playwrightPath, "src", "Playwright", "Core", "BrowserContext.cs");
  var browserContextCode = File.ReadAllText(browserContextPath);

  Console.WriteLine($"Patching BrowserContext init-script fallback call: {browserContextPath}");

  File.WriteAllText(browserContextPath, UsePatchrightInitScriptFallbackOption(browserContextCode, "BrowserContext"));
}

// Call the InstallInjectRouteAsync method when a clock is installed.
void PatchClock()
{
  var clockPath = Path.Combine(playwrightPath, "src", "Playwright", "Core", "Clock.cs");
  var clockCode = File.ReadAllText(clockPath);

  Console.WriteLine($"Patching Clock file: {clockPath}");

  var tree = CSharpSyntaxTree.ParseText(clockCode);
  var root = tree.GetRoot();
  var lineEndingStyle = DetectLineEndingStyle(root);
  var clockClass = root.GetClass("Clock");
  var installMethod = clockClass.GetMethods("InstallAsync").First();

  var originalBody = installMethod.Body!;
  var installMethodStatements = originalBody.Statements.ToList();

  if (!installMethodStatements[0].ToFullString().Contains("InstallInjectRouteAsync"))
  {
    installMethodStatements.Insert(0, SyntaxFactory.ParseStatement("await browserContext.InstallInjectRouteAsync().ConfigureAwait(false);")
      .WithLeadingTrivia(installMethodStatements[0].GetLeadingTrivia())
      .WithTrailingTrivia(lineEndingStyle, lineEndingStyle));

    var newInstallMethodBody = SyntaxFactory.Block(installMethodStatements)
      .WithOpenBraceToken(originalBody.OpenBraceToken)
      .WithCloseBraceToken(originalBody.CloseBraceToken);

    root = root.ReplaceNode(clockClass, clockClass.ReplaceNode(installMethod, installMethod.WithBody(newInstallMethodBody)));

    File.WriteAllText(clockPath, root.ToFullString());
  }
}

// Call the InstallInjectRouteAsync method when tracing is started.
void PatchTracing()
{
  var tracingPath = Path.Combine(playwrightPath, "src", "Playwright", "Core", "Tracing.cs");
  var tracingCode = File.ReadAllText(tracingPath);

  Console.WriteLine($"Patching Tracing file: {tracingPath}");

  var tree = CSharpSyntaxTree.ParseText(tracingCode);
  var root = tree.GetRoot();
  var lineEndingStyle = DetectLineEndingStyle(root);
  var clockClass = root.GetClass("Tracing");
  var startMethod = clockClass.GetMethods("StartAsync").First();

  var originalBody = startMethod.Body!;
  var startMethodStatements = originalBody.Statements.ToList();

  if (!startMethodStatements[0].ToFullString().Contains("InstallInjectRouteAsync"))
  {
    startMethodStatements.Insert(0, SyntaxFactory.ParseStatement("await ((BrowserContext)Parent!).InstallInjectRouteAsync().ConfigureAwait(false);")
      .WithLeadingTrivia(startMethodStatements[0].GetLeadingTrivia())
      .WithTrailingTrivia(lineEndingStyle, lineEndingStyle));

    var newStartMethodBody = SyntaxFactory.Block(startMethodStatements)
      .WithOpenBraceToken(originalBody.OpenBraceToken)
      .WithCloseBraceToken(originalBody.CloseBraceToken);

    root = root.ReplaceNode(clockClass, clockClass.ReplaceNode(startMethod, startMethod.WithBody(newStartMethodBody)));

    File.WriteAllText(tracingPath, root.ToFullString());
  }
}

// Add FocusControl property and clone statement to options classes.
void PatchOptionsClasses()
{
  foreach (var optionsClass in new[] { "BrowserTypeLaunchPersistentContextOptions", "BrowserTypeLaunchOptions", "BrowserNewPageOptions", "BrowserNewContextOptions" })
  {
    var optionsClassPath = Path.Combine(playwrightPath, "src", "Playwright", "API", "Generated", "Options", $"{optionsClass}.cs");
    var optionsClassCode = File.ReadAllText(optionsClassPath);

    Console.WriteLine($"Patching {optionsClass} file: {optionsClassPath}");

    File.WriteAllText(optionsClassPath, AddFocusControlToOptionsClass(optionsClassCode, optionsClass));
  }
}

// Add focusControl parameter to browser methods.
void PatchBrowser()
{
  var methodNamesToPatch = new[] { "NewContextAsync" };

  var browserPath = Path.Combine(playwrightPath, "src", "Playwright", "Core", "Browser.cs");
  var browserCode = File.ReadAllText(browserPath);

  Console.WriteLine($"Patching Browser file: {browserPath}");

  var updatedBrowserCode = AddDictionaryEntryToMethod(browserCode, "Browser", methodNamesToPatch, "focusControl", "options.FocusControl");

  // Parse the updated code to add FocusControl property assignment to NewPageAsync.
  var tree = CSharpSyntaxTree.ParseText(updatedBrowserCode);
  var root = tree.GetRoot();
  var browserClass = root.GetClass("Browser");
  var newPageMethod = browserClass.GetMethods("NewPageAsync").FirstOrDefault();

  if (newPageMethod is not null)
  {
    // Find the contextOptions object creation
    var objectCreation = newPageMethod.DescendantNodes()
      .OfType<ObjectCreationExpressionSyntax>()
      .FirstOrDefault(oc =>
        oc.Type is IdentifierNameSyntax ins &&
        ins.Identifier.Text == "BrowserNewContextOptions" &&
        oc.Initializer is not null);

    if (objectCreation?.Initializer is not null)
    {
      var expressions = objectCreation.Initializer.Expressions;

      // Check if FocusControl assignment already exists.
      var focusControlExists = expressions.Any(expr =>
        expr is AssignmentExpressionSyntax assignment &&
        assignment.Left is IdentifierNameSyntax identifierName &&
        identifierName.Identifier.Text == "FocusControl");

      if (!focusControlExists)
      {
        // Create the new FocusControl assignment.
        var newAssignment = SyntaxFactory.AssignmentExpression(
          SyntaxKind.SimpleAssignmentExpression,
          SyntaxFactory.IdentifierName("FocusControl"),
          SyntaxFactory.MemberAccessExpression(
            SyntaxKind.SimpleMemberAccessExpression,
            SyntaxFactory.IdentifierName("options"),
            SyntaxFactory.IdentifierName("FocusControl")))
          .WithOperatorToken(
            SyntaxFactory.Token(SyntaxKind.EqualsToken)
              .WithLeadingTrivia(SyntaxFactory.Space)
              .WithTrailingTrivia(SyntaxFactory.Space));

        // Get the first expression to copy trivia from
        var firstExpression = expressions.FirstOrDefault();
        if (firstExpression is not null)
        {
          newAssignment = newAssignment.WithTriviaFrom(firstExpression);
        }

        // Insert at the beginning.
        var newExpressions = expressions.Insert(0, newAssignment);

        // Build new separators list.
        var lineEndingStyle = DetectLineEndingStyle(root);
        var oldSeparators = expressions.GetSeparators().ToList();
        var newSeparators = new List<SyntaxToken> { SyntaxFactory.Token(SyntaxKind.CommaToken).WithTrailingTrivia(lineEndingStyle) };
        newSeparators.AddRange(oldSeparators);

        var newSeparatedList = SyntaxFactory.SeparatedList(newExpressions, newSeparators);
        var newInitializer = objectCreation.Initializer.WithExpressions(newSeparatedList);
        var newObjectCreation = objectCreation.WithInitializer(newInitializer);

        root = root.ReplaceNode(browserClass, browserClass.ReplaceNode(objectCreation, newObjectCreation));
        updatedBrowserCode = root.ToFullString();
      }
    }
  }

  File.WriteAllText(browserPath, updatedBrowserCode);
}

// Add focusControl parameter to browser type methods.
void PatchBrowserType()
{
  var methodNamesToPatch = new[] { "LaunchAsync", "LaunchPersistentContextAsync" };

  var browserPath = Path.Combine(playwrightPath, "src", "Playwright", "Core", "BrowserType.cs");
  var browserCode = File.ReadAllText(browserPath);

  Console.WriteLine($"Patching BrowserType file: {browserPath}");

  File.WriteAllText(browserPath, AddDictionaryEntryToMethod(browserCode, "BrowserType", methodNamesToPatch, "focusControl", "options.FocusControl"));
}

////////////////////////////////////////////////////////////////////////
// Playwright .NET 1.65+ (src/Playwright/Impl) patches.
////////////////////////////////////////////////////////////////////////

// Remove sourceURL from being appended to any scripts (patchright-nodejs: clientHelperPatch.ts).
void PatchClientHelperSourceUrl()
{
  var clientHelperPath = Path.Combine(playwrightPath, "src", "Playwright", "Impl", "ClientHelper.cs");

  Console.WriteLine($"Patching ClientHelper file: {clientHelperPath}");

  var root = CSharpSyntaxTree.ParseText(File.ReadAllText(clientHelperPath)).GetRoot();
  var lineEndingStyle = DetectLineEndingStyle(root);
  var addSourceUrlMethod = root.GetMethods("AddSourceUrlToScript").FirstOrDefault()
    ?? throw new InvalidOperationException($"AddSourceUrlToScript not found in {clientHelperPath}.");

  if (addSourceUrlMethod.Body is { } body && body.Statements.Count == 1 && body.Statements[0].ToString() == "return source;")
  {
    return;
  }

  var indentation = addSourceUrlMethod.GetIndentation().ToString();
  var newMethod = SyntaxFactory.ParseMemberDeclaration(
      $"internal static string AddSourceUrlToScript(string source, string path){lineEndingStyle}{indentation}{{{lineEndingStyle}{indentation}    return source;{lineEndingStyle}{indentation}}}")!
    .WithLeadingTrivia(addSourceUrlMethod.GetLeadingTrivia())
    .WithTrailingTrivia(addSourceUrlMethod.GetTrailingTrivia());

  File.WriteAllText(clientHelperPath, root.ReplaceNode(addSourceUrlMethod, newMethod).ToFullString());
}

// Add the isolatedContext field to the generated protocol params that the patched driver accepts it on
// (patchright: protocol/spec/{frame,handles,worker}.yml). The driver evaluates in the main world when it is missing.
void PatchProtocolIsolatedContext()
{
  var paramsClasses = new[]
  {
    "FrameEvaluateExpressionParams", "FrameEvaluateExpressionHandleParams", "FrameEvalOnSelectorParams", "FrameEvalOnSelectorAllParams", "FrameWaitForFunctionParams",
    "JSHandleEvaluateExpressionParams", "JSHandleEvaluateExpressionHandleParams",
    "ElementHandleEvalOnSelectorParams", "ElementHandleEvalOnSelectorAllParams",
    "WorkerEvaluateExpressionParams", "WorkerEvaluateExpressionHandleParams",
  };

  foreach (var paramsClass in paramsClasses)
  {
    AddProtocolField(paramsClass, "isolatedContext", "IsolatedContext", requireValidatorScheme: true);
  }
}

// Add the focusControl context option to the generated protocol (patchright: protocol/spec/mixins.yml ContextOptions).
void PatchProtocolFocusControl()
{
  var structsPath = Path.Combine(playwrightPath, "src", "Playwright", "Impl", "Protocol", "Generated", "Structs.cs");

  Console.WriteLine($"Patching IContextOptionsMixin in: {structsPath}");

  var structsCode = File.ReadAllText(structsPath);
  var root = CSharpSyntaxTree.ParseText(structsCode).GetRoot();
  var mixin = root.GetInterface("IContextOptionsMixin");

  if (!mixin.Members.OfType<PropertyDeclarationSyntax>().Any(p => p.Identifier.Text == "FocusControl"))
  {
    var lastMember = mixin.Members.Last();
    var newLine = DetectLineEndingStyle(root).ToString();
    var indentation = lastMember.GetIndentation().ToString();
    structsCode = structsCode.Insert(lastMember.Span.End, $"{newLine}{newLine}{indentation}bool? FocusControl {{ get; set; }}");
    File.WriteAllText(structsPath, structsCode);
  }

  // Every class with the context options. BrowserContextInitializerOptions only comes from the driver, which already
  // sends focusControl; it needs the property for the interface but has no scheme of its own to extend.
  foreach (var paramsClass in new[] { "BrowserNewContextParams", "BrowserNewContextForReuseParams", "BrowserTypeLaunchPersistentContextParams", "AndroidDeviceLaunchBrowserParams" })
  {
    AddProtocolField(paramsClass, "focusControl", "FocusControl", requireValidatorScheme: true);
  }

  AddProtocolField("BrowserContextInitializerOptions", "focusControl", "FocusControl", requireValidatorScheme: false);
}

// Add an optional bool field to a generated protocol class: the property, the IProtocolObject indexer (which the
// serializer reads) and the optional fields of its validator scheme (which decide what goes on the wire).
void AddProtocolField(string className, string wireName, string propertyName, bool requireValidatorScheme)
{
  var generatedPath = Path.Combine(playwrightPath, "src", "Playwright", "Impl", "Protocol", "Generated");
  var channelsPath = Path.Combine(generatedPath, "Channels.cs");
  var validatorPath = Path.Combine(generatedPath, "Validator.cs");

  Console.WriteLine($"Adding protocol field {className}.{wireName}");

  // --- Channels.cs: property and indexer ---
  var channelsCode = File.ReadAllText(channelsPath);
  var newLine = channelsCode.Contains("\r\n") ? "\r\n" : "\n";
  var root = CSharpSyntaxTree.ParseText(channelsCode).GetRoot();
  var paramsClass = root.DescendantNodes().OfType<ClassDeclarationSyntax>().FirstOrDefault(c => c.Identifier.Text == className)
    ?? throw new InvalidOperationException($"Protocol class {className} not found in {channelsPath}.");

  if (!paramsClass.Members.OfType<PropertyDeclarationSyntax>().Any(p => p.Identifier.Text == propertyName))
  {
    var indexer = paramsClass.Members.OfType<IndexerDeclarationSyntax>().FirstOrDefault()
      ?? throw new InvalidOperationException($"Protocol class {className} has no IProtocolObject indexer.");
    var indexerText = indexer.ToString();

    var discardArm = "_ => null,";
    var discardIndex = indexerText.IndexOf(discardArm, StringComparison.Ordinal);
    var lastCaseIndex = indexerText.LastIndexOf("case \"", StringComparison.Ordinal);
    if (discardIndex < 0 || lastCaseIndex < 0)
    {
      throw new InvalidOperationException($"Unexpected IProtocolObject indexer shape in {className}.");
    }

    var memberIndentation = indexer.GetIndentation().ToString();
    var armIndentation = LineIndentationAt(indexerText, discardIndex);
    var caseIndentation = LineIndentationAt(indexerText, lastCaseIndex);
    var lastCaseLineEnd = indexerText.IndexOf(newLine, lastCaseIndex, StringComparison.Ordinal);

    // Apply from the end so earlier offsets stay valid.
    indexerText = indexerText
      .Insert(lastCaseLineEnd, $"{newLine}{caseIndentation}case \"{wireName}\": {propertyName} = (bool?)value; break;")
      .Insert(discardIndex - armIndentation.Length, $"{armIndentation}\"{wireName}\" => {propertyName},{newLine}");

    channelsCode = channelsCode[..indexer.SpanStart]
      + $"public bool? {propertyName} {{ get; set; }}{newLine}{newLine}{memberIndentation}"
      + indexerText
      + channelsCode[indexer.Span.End..];

    File.WriteAllText(channelsPath, channelsCode);
  }

  // --- Validator.cs: optional field of the scheme ---
  var validatorCode = File.ReadAllText(validatorPath);
  var schemeStart = validatorCode.IndexOf($"Scheme[\"{className}\"] = ", StringComparison.Ordinal);
  if (schemeStart < 0)
  {
    if (requireValidatorScheme)
    {
      throw new InvalidOperationException($"Validator scheme for {className} not found in {validatorPath}.");
    }

    return;
  }

  var schemeEnd = validatorCode.IndexOf("Scheme[\"", schemeStart + 1, StringComparison.Ordinal);
  if (schemeEnd < 0)
  {
    schemeEnd = validatorCode.Length;
  }

  var scheme = validatorCode[schemeStart..schemeEnd];
  if (scheme.Contains($"(\"{wireName}\",", StringComparison.Ordinal))
  {
    return;
  }

  var closeIndex = scheme.LastIndexOf("]);", StringComparison.Ordinal);
  var firstEntryIndex = scheme.IndexOf("(\"", StringComparison.Ordinal);
  if (closeIndex < 0 || firstEntryIndex < 0)
  {
    throw new InvalidOperationException($"Unexpected validator scheme shape for {className}.");
  }

  var entryIndentation = LineIndentationAt(scheme, firstEntryIndex);
  var closeIndentation = LineIndentationAt(scheme, closeIndex);
  var entry = $"{entryIndentation}(\"{wireName}\", TBoolean),{newLine}";

  // A scheme with only required fields gets an optional list: "], [" before the closing "]);".
  var insertion = scheme.Contains("], [", StringComparison.Ordinal) ? entry : $"{closeIndentation}], [{newLine}{entry}";
  scheme = scheme.Insert(closeIndex - closeIndentation.Length, insertion);

  File.WriteAllText(validatorPath, validatorCode[..schemeStart] + scheme + validatorCode[schemeEnd..]);
}

// Add the isolatedContext parameter to the evaluate methods of the client and its interfaces, and send it to the
// driver (patchright-nodejs: frame/page/locator/jsHandle/elementHandle/workerPatch.ts).
void PatchImplIsolatedContext()
{
  var targets = new (string Type, string[] Methods)[]
  {
    ("Frame", ["EvaluateAsync", "EvaluateHandleAsync", "EvalOnSelectorAsync", "EvalOnSelectorAllAsync", "WaitForFunctionAsync"]),
    ("Page", ["EvaluateAsync", "EvaluateHandleAsync", "EvalOnSelectorAsync", "EvalOnSelectorAllAsync", "WaitForFunctionAsync"]),
    ("Locator", ["EvaluateAsync", "EvaluateHandleAsync", "EvaluateAllAsync", "WaitForFunctionAsync"]),
    ("JSHandle", ["EvaluateAsync", "EvaluateHandleAsync"]),
    ("ElementHandle", ["EvalOnSelectorAsync", "EvalOnSelectorAllAsync"]),
    ("Worker", ["EvaluateAsync", "EvaluateHandleAsync"]),
  };

  foreach (var (type, methods) in targets)
  {
    var implPath = Path.Combine(playwrightPath, "src", "Playwright", "Impl", $"{type}.cs");
    Console.WriteLine($"Patching {type} file: {implPath}");
    File.WriteAllText(implPath, AddIsolatedContextToImplMethods(File.ReadAllText(implPath), type, isolatedContextDefaultValue, methods));

    // The interface only gets the parameter: AddIsolatedContextToMethods finds no calls to patch in declarations.
    var interfacePath = Path.Combine(playwrightPath, "src", "Playwright", "API", "Generated", $"I{type}.cs");
    Console.WriteLine($"Patching generated I{type} file: {interfacePath}");
    var interfaceCode = File.ReadAllText(interfacePath);
    var patchedInterfaceCode = AddIsolatedContextParamDocs(
      AddIsolatedContextToMethods(interfaceCode, $"I{type}", isolatedContextDefaultValue, methods), $"I{type}", methods);

    var interfaceRoot = CSharpSyntaxTree.ParseText(patchedInterfaceCode).GetRoot();
    var unpatched = interfaceRoot.GetInterface($"I{type}").Members.OfType<MethodDeclarationSyntax>()
      .Where(m => methods.Contains(m.Identifier.Text) && !m.ParameterList.Parameters.Any(p => p.Identifier.Text == "isolatedContext"))
      .Select(m => m.Identifier.Text)
      .ToList();
    if (unpatched.Count > 0 || !methods.All(name => interfaceRoot.GetInterface($"I{type}").GetMethods(name).Any()))
    {
      throw new InvalidOperationException($"I{type} was not fully patched with isolatedContext (missing or unpatched: {string.Join(", ", unpatched.DefaultIfEmpty("method not found"))}).");
    }

    File.WriteAllText(interfacePath, patchedInterfaceCode);
  }
}

// Pass focusControl from the options classes to the protocol context options.
void PatchImplFocusControl()
{
  var implPath = Path.Combine(playwrightPath, "src", "Playwright", "Impl");

  // BrowserContext.PrepareBrowserContextParamsAsync fills the context options of every params class (IContextOptionsMixin).
  var browserContextPath = Path.Combine(implPath, "BrowserContext.cs");
  Console.WriteLine($"Patching BrowserContext focusControl: {browserContextPath}");
  var root = CSharpSyntaxTree.ParseText(File.ReadAllText(browserContextPath)).GetRoot();
  var prepareMethod = root.GetMethods("PrepareBrowserContextParamsAsync").FirstOrDefault()
    ?? throw new InvalidOperationException("PrepareBrowserContextParamsAsync not found in BrowserContext.cs.");
  if (!prepareMethod.Body!.Statements.Any(s => AssignsToExpression(s, "contextParams.FocusControl")))
  {
    var statements = prepareMethod.Body.Statements.ToList();
    var anchorIndex = statements.FindIndex(s => AssignsToExpression(s, "contextParams.BaseURL"));
    if (anchorIndex < 0)
    {
      throw new InvalidOperationException("contextParams.BaseURL assignment not found in PrepareBrowserContextParamsAsync.");
    }

    statements.Insert(anchorIndex + 1, SyntaxFactory.ParseStatement("contextParams.FocusControl = options.FocusControl;").WithTriviaFrom(statements[anchorIndex]));
    var newBody = prepareMethod.Body.WithStatements(SyntaxFactory.List(statements));
    root = root.ReplaceNode(prepareMethod, prepareMethod.WithBody(newBody));
    File.WriteAllText(browserContextPath, root.ToFullString());
  }

  // BrowserType.LaunchPersistentContextAsync copies its options into a BrowserNewContextOptions one by one.
  var browserTypePath = Path.Combine(implPath, "BrowserType.cs");
  Console.WriteLine($"Patching BrowserType focusControl: {browserTypePath}");
  File.WriteAllText(browserTypePath, AddAssignmentToObjectCreationInMethod(File.ReadAllText(browserTypePath), "LaunchPersistentContextAsync",
    oc => oc is ObjectCreationExpressionSyntax { Type: IdentifierNameSyntax { Identifier.Text: "BrowserNewContextOptions" } },
    "FocusControl", "options.FocusControl"));

  // Browser.NewPageAsync copies its options into the options of NewContextAsync one by one.
  var browserPath = Path.Combine(implPath, "Browser.cs");
  Console.WriteLine($"Patching Browser focusControl: {browserPath}");
  File.WriteAllText(browserPath, AddAssignmentToObjectCreationInMethod(File.ReadAllText(browserPath), "NewPageAsync",
    oc => oc.Parent is ArgumentSyntax { Parent.Parent: InvocationExpressionSyntax invocation } && invocation.Expression.ToString().EndsWith("NewContextAsync", StringComparison.Ordinal),
    "FocusControl", "options?.FocusControl"));
}

// Patchright (patchright.patch, playwright-core/src/client/browserContext.ts) wraps the client's own accept/dismiss of a dialog that has no
// listener in _wrapApiCall(..., { internal: true }). Without it the Patchright driver traces the automatic dismiss as a
// "Dismiss dialog" action (upstream test TR-002 "should use the correct title for event driven callbacks").
void PatchImplDialogAutoHandling()
{
  var browserContextPath = Path.Combine(playwrightPath, "src", "Playwright", "Impl", "BrowserContext.cs");
  Console.WriteLine($"Patching BrowserContext dialog auto-handling: {browserContextPath}");

  var replacements = new (string From, string To)[]
  {
    ("dialog.AcceptAsync(new(), TimeoutSettings.NoTimeout).IgnoreException();",
     "dialogObject.WrapApiCallAsync(() => dialog.AcceptAsync(new(), TimeoutSettings.NoTimeout), new() { Internal = true }).IgnoreException();"),
    ("dialog.DismissAsync(new(), TimeoutSettings.NoTimeout).IgnoreException();",
     "dialogObject.WrapApiCallAsync(() => dialog.DismissAsync(new(), TimeoutSettings.NoTimeout), new() { Internal = true }).IgnoreException();"),
  };

  var content = File.ReadAllText(browserContextPath);
  foreach (var (from, to) in replacements)
  {
    if (content.Contains(to, StringComparison.Ordinal))
    {
      continue;
    }

    var count = content.Split(from).Length - 1;
    if (count != 1)
    {
      throw new InvalidOperationException($"Expected '{from}' once in {browserContextPath}, found it {count} times. Playwright has probably changed the dialog handling.");
    }

    content = content.Replace(from, to, StringComparison.Ordinal);
  }

  File.WriteAllText(browserContextPath, content);
}

// Generic method to patch methods by adding async, replacing return with await, and injecting a statement at the beginning.
static MethodDeclarationSyntax PatchMethodWithInjectedStatement(MethodDeclarationSyntax methodDeclaration, string statementToInject, SyntaxTriviaList indentation, SyntaxTrivia lineEndingStyle)
{
  bool isArrowFunction = methodDeclaration.ExpressionBody is not null;
  var originalBody = methodDeclaration.Body!;

  // Handle arrow function syntax.
  if (isArrowFunction)
  {
    var arrowExpression = methodDeclaration.ExpressionBody!.Expression;

    if (arrowExpression is InvocationExpressionSyntax invocation &&
        invocation.Expression is SimpleNameSyntax simpleName &&
        simpleName.Identifier.Text == "SendMessageToServerAsync")
    {
      // Check if ConfigureAwait is already present.
      var hasConfigureAwait = invocation.DescendantNodes()
        .OfType<MemberAccessExpressionSyntax>()
        .Any(m => m.Name.Identifier.Text == "ConfigureAwait");

      if (!hasConfigureAwait)
      {
        // Add .ConfigureAwait(false)
        var configureAwaitInvocation = SyntaxFactory.InvocationExpression(
          SyntaxFactory.MemberAccessExpression(
            SyntaxKind.SimpleMemberAccessExpression,
            invocation,
            SyntaxFactory.IdentifierName("ConfigureAwait")),
          SyntaxFactory.ArgumentList(
            SyntaxFactory.SingletonSeparatedList(
              SyntaxFactory.Argument(
                SyntaxFactory.LiteralExpression(SyntaxKind.FalseLiteralExpression)))));

        arrowExpression = configureAwaitInvocation;
      }
    }

    // Convert arrow function to block body with await.
    var awaitExpression = SyntaxFactory.AwaitExpression(arrowExpression)
      .WithAwaitKeyword(
        SyntaxFactory.Token(SyntaxKind.AwaitKeyword)
          .WithTrailingTrivia(SyntaxFactory.Space));

    // Can't really figure out how to get the correct indentation here for the new code block statements.
    // Since there was only one statement in the original arrow function, we can just double indent all new statements to line them up.
    var doubleIndentation = SyntaxFactory.TriviaList(indentation).AddRange(indentation);

    // Create statements list with injected statement and await.
    var statements = new List<StatementSyntax>
        {
          SyntaxFactory.ParseStatement(statementToInject)
            .WithLeadingTrivia(doubleIndentation)
            .WithTrailingTrivia(lineEndingStyle, lineEndingStyle),
          SyntaxFactory.ExpressionStatement(awaitExpression)
            .WithLeadingTrivia(doubleIndentation)
            .WithTrailingTrivia(lineEndingStyle)
        };

    var newMethodBody = SyntaxFactory.Block(statements)
      .WithOpenBraceToken(
        SyntaxFactory.Token(SyntaxKind.OpenBraceToken)
          .WithLeadingTrivia(indentation)
          .WithTrailingTrivia(lineEndingStyle))
      .WithCloseBraceToken(
        SyntaxFactory.Token(SyntaxKind.CloseBraceToken)
          .WithLeadingTrivia(indentation)
          .WithTrailingTrivia(lineEndingStyle));

    // Remove expression body and add block body.
    methodDeclaration = methodDeclaration
      .WithExpressionBody(null)
      .WithSemicolonToken(default)
      .WithBody(newMethodBody);
  }
  else
  {
    // Handle regular method body.
    var methodStatements = methodDeclaration.Body!.Statements.ToList();

    // Insert the injected statement at the beginning.
    methodStatements.Insert(0, SyntaxFactory.ParseStatement(statementToInject)
      .WithLeadingTrivia(methodStatements[0].GetLeadingTrivia())
      .WithTrailingTrivia(lineEndingStyle, lineEndingStyle));

    var newMethodBody = SyntaxFactory.Block(methodStatements);

    // Find and replace any return statement with and await statement.
    var returnStatement = newMethodBody.DescendantNodes()
      .OfType<ReturnStatementSyntax>()
      .FirstOrDefault(r => r.Expression is InvocationExpressionSyntax inv &&
        inv.Expression is SimpleNameSyntax simpleName &&
        simpleName.Identifier.Text == "SendMessageToServerAsync");

    if (returnStatement is not null)
    {
      var invocation = (InvocationExpressionSyntax)returnStatement.Expression!;

      // Check if ConfigureAwait is already present.
      var hasConfigureAwait = invocation.DescendantNodes()
        .OfType<MemberAccessExpressionSyntax>()
        .Any(m => m.Name.Identifier.Text == "ConfigureAwait");

      if (!hasConfigureAwait)
      {
        // Add .ConfigureAwait(false)
        var configureAwaitInvocation = SyntaxFactory.InvocationExpression(
          SyntaxFactory.MemberAccessExpression(
            SyntaxKind.SimpleMemberAccessExpression,
            invocation,
            SyntaxFactory.IdentifierName("ConfigureAwait")),
          SyntaxFactory.ArgumentList(
            SyntaxFactory.SingletonSeparatedList(
              SyntaxFactory.Argument(
                SyntaxFactory.LiteralExpression(SyntaxKind.FalseLiteralExpression)))));

        // Create await expression statement.
        var awaitStatement = SyntaxFactory.ExpressionStatement(
          SyntaxFactory.AwaitExpression(configureAwaitInvocation)
            .WithAwaitKeyword(
              SyntaxFactory.Token(SyntaxKind.AwaitKeyword)
                .WithTrailingTrivia(SyntaxFactory.Space)))
          .WithTriviaFrom(returnStatement);

        newMethodBody = newMethodBody.ReplaceNode(returnStatement, awaitStatement);
      }
    }

    methodDeclaration = methodDeclaration.WithBody(newMethodBody
      .WithOpenBraceToken(originalBody.OpenBraceToken)
      .WithCloseBraceToken(originalBody.CloseBraceToken));
  }

  // Add async modifier if not present.
  var newMethodModifiers = methodDeclaration.Modifiers;
  if (!newMethodModifiers.Any(m => m.IsKind(SyntaxKind.AsyncKeyword)))
  {
    newMethodModifiers = newMethodModifiers.Add(SyntaxFactory.Token(SyntaxKind.AsyncKeyword).WithTrailingTrivia(SyntaxFactory.Space));
    methodDeclaration = methodDeclaration.WithModifiers(newMethodModifiers);
  }

  return methodDeclaration;
}

// Method to add isolatedContext parameter to specified methods provided.
// This will also patch pass-through calls to private methods as needed and add the dictionary entry to SendMessageToServerAsync calls.
static string AddIsolatedContextToMethods(string code, string typeName, bool defaultValue, IEnumerable<string> methodNames)
{
  var tree = CSharpSyntaxTree.ParseText(code);
  var root = tree.GetRoot();
  var lineEndingStyle = DetectLineEndingStyle(root);
  var methodMissingIsolatedContextParam = new Func<MethodDeclarationSyntax, bool>(method => !method.ParameterList.Parameters.Any(p => p.Identifier.Text == "isolatedContext"));

  foreach (var methodName in methodNames)
  {
    // Find all overloads of the method in the current class.
    var methods = root
      .GetType(typeName)
      .GetMethods(methodName)
      .Where(methodMissingIsolatedContextParam);

    foreach (var method in methods)
    {
      var currentMethod = root
        .GetType(typeName)
        .GetMethods(methodName)
        .First(methodMissingIsolatedContextParam);

      // Find the first invocation of SendMessageToServerAsync and patch the dictionary parameter.
      var sendInvocationExpression = currentMethod.DescendantNodes()
        .OfType<InvocationExpressionSyntax>()
        .FirstOrDefault(inv => inv.Expression is SimpleNameSyntax simpleName && simpleName.Identifier.Text == "SendMessageToServerAsync");

      if (sendInvocationExpression is not null)
      {
        var dictObjCreation = sendInvocationExpression.ArgumentList.Arguments.FirstOrDefault(a => a.Expression is ObjectCreationExpressionSyntax);
        if (dictObjCreation is not null)
        {
          var objectCreation = dictObjCreation.Expression as ObjectCreationExpressionSyntax;

          // Create the new assignment expression.
          // New Code: ["isolatedContext"] = isolatedContext
          var newEntry = SyntaxFactory.AssignmentExpression(
             SyntaxKind.SimpleAssignmentExpression,
             SyntaxFactory.ImplicitElementAccess(
               SyntaxFactory.BracketedArgumentList(
                 SyntaxFactory.SingletonSeparatedList(
                   SyntaxFactory.Argument(
                     SyntaxFactory.LiteralExpression(
                       SyntaxKind.StringLiteralExpression,
                       SyntaxFactory.Literal("isolatedContext")))))),
             SyntaxFactory.IdentifierName("isolatedContext"))
             .WithOperatorToken(
               SyntaxFactory.Token(SyntaxKind.EqualsToken)
                .WithLeadingTrivia(SyntaxFactory.Space)
                .WithTrailingTrivia(SyntaxFactory.Space));

          // Get existing expressions and determine the trivia to use.
          var existingExpressions = objectCreation!.Initializer!.Expressions;

          // Add proper leading trivia (newline and indentation) to match existing entries.
          if (existingExpressions.Count > 0)
          {
            var lastExpression = existingExpressions.Last();
            newEntry = newEntry.WithTriviaFrom(lastExpression);
          }

          // Create a new separated syntax list with the new entry.
          var separator = SyntaxFactory.Token(SyntaxKind.CommaToken);
          var newExpressions = existingExpressions.Add(newEntry);
          var newSeparatedList = SyntaxFactory.SeparatedList(newExpressions, existingExpressions.GetSeparators().Append(separator.WithTrailingTrivia(lineEndingStyle)));

          var newInitializer = objectCreation.Initializer.WithExpressions(newSeparatedList);
          var newObjectCreation = objectCreation.WithInitializer(newInitializer);

          root = root.ReplaceNode(currentMethod, currentMethod.ReplaceNode(objectCreation, newObjectCreation));

          // Refresh the current method reference after root update.
          currentMethod = root
            .GetType(typeName)
            .GetMethods(methodName)
            .First(methodMissingIsolatedContextParam);
        }
      }

      // The Playwright code has some passthrough calls to private methods or chain calls to frames which then call SendMessageToServerAsync (handled above).
      // Need to detect these and pass-through the isolatedContext parameter.
      var passthroughInvocationExpression = currentMethod.DescendantNodes()
        .OfType<InvocationExpressionSyntax>()
        .FirstOrDefault(inv =>
        {
          // Direct method call (e.g., EvaluateAsync(...))
          if (inv.Expression is SimpleNameSyntax simpleName)
          {
            return simpleName.Identifier.Text.StartsWith("_eval") || simpleName.Identifier.Text.StartsWith("Eval");
          }

          // Member access calls (e.g., h.EvaluateAsync(...) or _frame.EvalOnSelectorAllAsync(...))
          if (inv.Expression is MemberAccessExpressionSyntax memberAccess)
          {
            return memberAccess.Name.Identifier.Text.StartsWith("Eval");
          }

          return false;
        });

      if (passthroughInvocationExpression is not null)
      {
        // Create the new named argument.
        // New Code: isolatedContext: isolatedContext
        var newArgument = SyntaxFactory.Argument(
            SyntaxFactory.IdentifierName("isolatedContext"))
          .WithNameColon(
            SyntaxFactory.NameColon(
              SyntaxFactory.IdentifierName("isolatedContext"))
            .WithLeadingTrivia(SyntaxFactory.Space)
            .WithTrailingTrivia(SyntaxFactory.Space));

        // Create new argument list with the additional argument.
        var newArgumentList = passthroughInvocationExpression.ArgumentList.AddArguments(newArgument);

        // Create the new invocation expression.
        var newPassthroughInvocationExpression = passthroughInvocationExpression.WithArgumentList(newArgumentList);

        // Replace in the syntax tree.
        root = root.ReplaceNode(currentMethod, currentMethod.ReplaceNode(passthroughInvocationExpression, newPassthroughInvocationExpression));

        // Refresh the current method reference after root update.
        currentMethod = root
          .GetType(typeName)
          .GetMethods(methodName)
          .First(methodMissingIsolatedContextParam);
      }

      // Add isolatedContext parameter with default value of true.
      // New Code: bool isolatedContext = true
      var isolatedContextParam = SyntaxFactory.Parameter(
        SyntaxFactory.Identifier("isolatedContext"))
        .WithType(
          SyntaxFactory.PredefinedType(
            SyntaxFactory.Token(SyntaxKind.BoolKeyword))
        .WithTrailingTrivia(SyntaxFactory.Space))
        .WithDefault(
          SyntaxFactory.EqualsValueClause(
            SyntaxFactory.Token(SyntaxKind.EqualsToken)
              .WithLeadingTrivia(SyntaxFactory.Space)
              .WithTrailingTrivia(SyntaxFactory.Space),
            defaultValue ? SyntaxFactory.LiteralExpression(SyntaxKind.TrueLiteralExpression) : SyntaxFactory.LiteralExpression(SyntaxKind.FalseLiteralExpression)));

      // Add leading space if there are existing parameters.
      var newParameterList = currentMethod.ParameterList.Parameters.Count > 0
          ? currentMethod.ParameterList.AddParameters(isolatedContextParam.WithLeadingTrivia(SyntaxFactory.Space))
          : currentMethod.ParameterList.AddParameters(isolatedContextParam);

      // Replace the method in the syntax tree and update root.
      root = root.ReplaceNode(currentMethod, currentMethod.WithParameterList(newParameterList));
    }
  }

  return root.ToFullString();
}

// Playwright .NET 1.65+: add the isolatedContext parameter to client methods (src/Playwright/Impl) and use it.
// - Calls to the generated channel (e.g. _channel.EvaluateExpressionAsync(new() { ... })) get "IsolatedContext = isolatedContext".
// - Calls that pass through to another patched method (e.g. _mainFrame.EvaluateAsync(...), h.EvaluateAsync(...) or the
//   JsonElement overloads) get "isolatedContext: isolatedContext".
// Every patched overload must contain at least one such call, so an upstream refactor fails loudly instead of silently
// evaluating in the main world.
static string AddIsolatedContextToImplMethods(string code, string className, bool defaultValue, IEnumerable<string> methodNames)
{
  string[] channelMethods = ["EvaluateExpressionAsync", "EvaluateExpressionHandleAsync", "EvalOnSelectorAsync", "EvalOnSelectorAllAsync", "WaitForFunctionAsync"];
  string[] passthroughMethods = ["EvaluateAsync", "EvaluateHandleAsync", "EvaluateAllAsync", "EvalOnSelectorAsync", "EvalOnSelectorAllAsync", "WaitForFunctionAsync"];

  var root = CSharpSyntaxTree.ParseText(code).GetRoot();
  var methodNameList = methodNames.ToList();

  static bool MissingParam(MethodDeclarationSyntax method) => !method.ParameterList.Parameters.Any(p => p.Identifier.Text == "isolatedContext");

  static string? InvokedName(InvocationExpressionSyntax invocation) => invocation.Expression switch
  {
    MemberAccessExpressionSyntax memberAccess => memberAccess.Name.Identifier.Text,
    SimpleNameSyntax simpleName => simpleName.Identifier.Text,
    _ => null,
  };

  static bool IsChannelReceiver(InvocationExpressionSyntax invocation)
    => invocation.Expression is MemberAccessExpressionSyntax memberAccess &&
       (memberAccess.Expression.ToString().EndsWith("_channel", StringComparison.Ordinal) ||
        memberAccess.Expression.ToString().EndsWith("_elementChannel", StringComparison.Ordinal));

  foreach (var methodName in methodNameList)
  {
    var overloadCount = root.GetClass(className).GetMethods(methodName).Count();
    if (overloadCount == 0)
    {
      throw new InvalidOperationException($"{className}.{methodName} not found.");
    }

    while (root.GetClass(className).GetMethods(methodName).FirstOrDefault(MissingParam) is { } method)
    {
      var channelCalls = method.DescendantNodes().OfType<InvocationExpressionSyntax>()
        .Where(inv => IsChannelReceiver(inv) && channelMethods.Contains(InvokedName(inv)))
        .ToList();
      var passthroughCalls = method.DescendantNodes().OfType<InvocationExpressionSyntax>()
        .Where(inv => !IsChannelReceiver(inv) && passthroughMethods.Contains(InvokedName(inv)))
        .ToList();

      if (channelCalls.Count + passthroughCalls.Count == 0)
      {
        throw new InvalidOperationException($"{className}.{methodName}: no channel or pass-through call found to forward isolatedContext to.");
      }

      var patchedMethod = method.ReplaceNodes(channelCalls.Concat(passthroughCalls), (original, rewritten) =>
      {
        if (channelCalls.Contains(original))
        {
          var paramsArgument = rewritten.ArgumentList.Arguments.FirstOrDefault()?.Expression as BaseObjectCreationExpressionSyntax;
          if (paramsArgument?.Initializer is null)
          {
            throw new InvalidOperationException($"{className}.{methodName}: the params of {InvokedName(original)} are not an object initializer.");
          }

          return rewritten.ReplaceNode(paramsArgument.Initializer, AddInitializerAssignment(paramsArgument.Initializer, "IsolatedContext", "isolatedContext"));
        }

        var namedArgument = SyntaxFactory.Argument(SyntaxFactory.IdentifierName("isolatedContext"))
          .WithNameColon(SyntaxFactory.NameColon(SyntaxFactory.IdentifierName("isolatedContext")).WithLeadingTrivia(SyntaxFactory.Space).WithTrailingTrivia(SyntaxFactory.Space));
        return rewritten.WithArgumentList(rewritten.ArgumentList.AddArguments(namedArgument));
      });

      var isolatedContextParam = SyntaxFactory.Parameter(SyntaxFactory.Identifier("isolatedContext"))
        .WithType(SyntaxFactory.PredefinedType(SyntaxFactory.Token(SyntaxKind.BoolKeyword)).WithTrailingTrivia(SyntaxFactory.Space))
        .WithDefault(SyntaxFactory.EqualsValueClause(
          SyntaxFactory.Token(SyntaxKind.EqualsToken).WithLeadingTrivia(SyntaxFactory.Space).WithTrailingTrivia(SyntaxFactory.Space),
          SyntaxFactory.LiteralExpression(defaultValue ? SyntaxKind.TrueLiteralExpression : SyntaxKind.FalseLiteralExpression)));

      patchedMethod = patchedMethod.WithParameterList(patchedMethod.ParameterList.AddParameters(
        patchedMethod.ParameterList.Parameters.Count > 0 ? isolatedContextParam.WithLeadingTrivia(SyntaxFactory.Space) : isolatedContextParam));

      root = root.ReplaceNode(method, patchedMethod);
    }
  }

  return root.ToFullString();
}

// Document the isolatedContext parameter on the public interface methods (after the last <param> tag), so the
// package has IntelliSense for it and the build has no CS1573 warnings.
static string AddIsolatedContextParamDocs(string code, string interfaceName, IEnumerable<string> methodNames)
{
  const string Doc = "<param name=\"isolatedContext\">Patchright: when <c>true</c>, the script runs in an isolated execution context that the page's own scripts cannot see. Pass <c>false</c> to run it in the page's main world, for example to read globals that the page defines.</param>";

  var root = CSharpSyntaxTree.ParseText(code).GetRoot();
  var newLine = DetectLineEndingStyle(root).ToString();
  var names = methodNames.ToHashSet();

  var methods = root.GetInterface(interfaceName).Members.OfType<MethodDeclarationSyntax>()
    .Where(m => names.Contains(m.Identifier.Text) && m.ParameterList.Parameters.Any(p => p.Identifier.Text == "isolatedContext"))
    .ToList();

  root = root.ReplaceNodes(methods, (original, rewritten) =>
  {
    var trivia = rewritten.GetLeadingTrivia().ToFullString();
    var lastParam = trivia.LastIndexOf("</param>", StringComparison.Ordinal);
    if (trivia.Contains("name=\"isolatedContext\"", StringComparison.Ordinal) || lastParam < 0)
    {
      return rewritten;
    }

    var lineEnd = trivia.IndexOf('\n', lastParam);
    var lineStart = trivia.LastIndexOf('\n', lastParam) + 1;
    var prefix = trivia[lineStart..trivia.IndexOf("///", lineStart, StringComparison.Ordinal)];
    var insertAt = lineEnd < 0 ? trivia.Length : lineEnd + 1;
    var newTrivia = trivia.Insert(insertAt, $"{prefix}/// {Doc}{newLine}");

    return rewritten.WithLeadingTrivia(SyntaxFactory.ParseLeadingTrivia(newTrivia));
  });

  return root.ToFullString();
}

// Add "name = value" to an object initializer, keeping its single-line or multi-line (trailing comma) style.
static InitializerExpressionSyntax AddInitializerAssignment(InitializerExpressionSyntax initializer, string name, string value)
{
  var expressions = initializer.Expressions;
  if (expressions.OfType<AssignmentExpressionSyntax>().Any(a => a.Left is IdentifierNameSyntax identifier && identifier.Identifier.Text == name))
  {
    return initializer;
  }

  var assignment = SyntaxFactory.AssignmentExpression(SyntaxKind.SimpleAssignmentExpression, SyntaxFactory.IdentifierName(name), SyntaxFactory.ParseExpression(value))
    .WithOperatorToken(SyntaxFactory.Token(SyntaxKind.EqualsToken).WithLeadingTrivia(SyntaxFactory.Space).WithTrailingTrivia(SyntaxFactory.Space));

  if (expressions.Count == 0)
  {
    return initializer.WithExpressions(SyntaxFactory.SingletonSeparatedList<ExpressionSyntax>(assignment.WithLeadingTrivia(SyntaxFactory.Space).WithTrailingTrivia(SyntaxFactory.Space)));
  }

  var last = expressions.Last();
  var separators = expressions.GetSeparators().ToList();
  var nodes = expressions.ToList();

  if (separators.Count == nodes.Count)
  {
    // Multi-line style with a trailing comma: one entry per line.
    nodes.Add(assignment.WithLeadingTrivia(last.GetLeadingTrivia()));
    separators.Add(separators[^1]);
  }
  else
  {
    // Single-line style: "{ A = a, B = b }".
    nodes[^1] = last.WithTrailingTrivia();
    nodes.Add(assignment.WithTrailingTrivia(last.GetTrailingTrivia()));
    separators.Add(SyntaxFactory.Token(SyntaxKind.CommaToken).WithTrailingTrivia(SyntaxFactory.Space));
  }

  return initializer.WithExpressions(SyntaxFactory.SeparatedList(nodes, separators));
}

// Add "name = value" to the object initializer in a method that matches the predicate. Throws when it is not found.
static string AddAssignmentToObjectCreationInMethod(string code, string methodName, Func<BaseObjectCreationExpressionSyntax, bool> predicate, string name, string value)
{
  var root = CSharpSyntaxTree.ParseText(code).GetRoot();
  var method = root.GetMethods(methodName).FirstOrDefault() ?? throw new InvalidOperationException($"{methodName} not found.");
  var objectCreation = method.DescendantNodes().OfType<BaseObjectCreationExpressionSyntax>().FirstOrDefault(oc => oc.Initializer is not null && predicate(oc))
    ?? throw new InvalidOperationException($"{methodName}: the expected options object initializer was not found.");

  return root.ReplaceNode(objectCreation.Initializer!, AddInitializerAssignment(objectCreation.Initializer!, name, value)).ToFullString();
}

// The whitespace at the start of the line that contains the given index.
static string LineIndentationAt(string text, int index)
{
  var lineStart = text.LastIndexOf('\n', Math.Max(0, index - 1)) + 1;
  var end = lineStart;
  while (end < text.Length && (text[end] == ' ' || text[end] == '\t'))
  {
    end++;
  }

  return text[lineStart..end];
}

// Method to add the Patchright init-script marker to route fallback options.
static string AddPatchrightInitScriptToRouteFallbackOptions(string code)
{
  var tree = CSharpSyntaxTree.ParseText(code);
  var root = tree.GetRoot();
  var lineEndingStyle = DetectLineEndingStyle(root);
  var routeFallbackOptionsClass = root.GetClass("RouteFallbackOptions");

  var patchrightInitScriptPropertyExists = routeFallbackOptionsClass.Members
    .OfType<PropertyDeclarationSyntax>()
    .Any(p => p.Identifier.Text == "PatchrightInitScript");

  if (!patchrightInitScriptPropertyExists)
  {
    var urlProperty = routeFallbackOptionsClass.Members
      .OfType<PropertyDeclarationSyntax>()
      .First(p => p.Identifier.Text == "Url");
    var indentation = urlProperty.GetIndentation();

    var patchrightInitScriptProperty = SyntaxFactory.ParseMemberDeclaration("""
          [JsonPropertyName("patchrightInitScript")]
          public bool? PatchrightInitScript { get; set; }
          """)!
      .WithFullIndentation(indentation, lineEndingStyle)
      .WithLeadingTrivia(SyntaxFactory.TriviaList().Add(lineEndingStyle).AddRange(indentation))
      .WithTrailingTrivia(lineEndingStyle);

    var urlPropertyIndex = routeFallbackOptionsClass.Members.IndexOf(urlProperty);
    root = root.ReplaceNode(routeFallbackOptionsClass, routeFallbackOptionsClass.WithMembers(
      routeFallbackOptionsClass.Members.Insert(urlPropertyIndex, patchrightInitScriptProperty)));

    routeFallbackOptionsClass = root.GetClass("RouteFallbackOptions");
  }

  var copyConstructor = routeFallbackOptionsClass.Members
    .OfType<ConstructorDeclarationSyntax>()
    .FirstOrDefault(c =>
      c.ParameterList.Parameters.Count == 1 &&
      c.ParameterList.Parameters[0].Type is IdentifierNameSyntax typeName &&
      typeName.Identifier.Text == "RouteFallbackOptions");

  if (copyConstructor?.Body is not null &&
      !copyConstructor.Body.Statements.Any(statement => AssignsToIdentifier(statement, "PatchrightInitScript")))
  {
    var constructorStatements = copyConstructor.Body.Statements.ToList();
    var urlAssignmentIndex = constructorStatements.FindIndex(statement => AssignsToIdentifier(statement, "Url"));
    var insertionIndex = urlAssignmentIndex >= 0 ? urlAssignmentIndex : constructorStatements.Count;
    var triviaSource = urlAssignmentIndex >= 0 ? constructorStatements[urlAssignmentIndex] : constructorStatements.LastOrDefault();

    var patchrightInitScriptAssignment = SyntaxFactory.ParseStatement("PatchrightInitScript = clone.PatchrightInitScript;");
    if (triviaSource is not null)
    {
      patchrightInitScriptAssignment = patchrightInitScriptAssignment.WithTriviaFrom(triviaSource);
    }

    constructorStatements.Insert(insertionIndex, patchrightInitScriptAssignment);

    var newConstructorBody = SyntaxFactory.Block(constructorStatements)
      .WithOpenBraceToken(copyConstructor.Body.OpenBraceToken)
      .WithCloseBraceToken(copyConstructor.Body.CloseBraceToken);

    root = root.ReplaceNode(routeFallbackOptionsClass, routeFallbackOptionsClass.ReplaceNode(copyConstructor, copyConstructor.WithBody(newConstructorBody)));
  }

  return root.ToFullString();
}

// Method to preserve Patchright init-script fallback markers across fallback override merges.
static string AddPatchrightInitScriptToFallbackOverrides(string code)
{
  var tree = CSharpSyntaxTree.ParseText(code);
  var root = tree.GetRoot();
  var requestClass = root.GetClass("Request");
  var applyFallbackOverridesMethod = requestClass.GetMethods("ApplyFallbackOverrides").First();

  if (applyFallbackOverridesMethod.Body is null ||
      applyFallbackOverridesMethod.Body.Statements.Any(statement => AssignsToExpression(statement, "_fallbackOverrides.PatchrightInitScript")))
  {
    return root.ToFullString();
  }

  var methodStatements = applyFallbackOverridesMethod.Body.Statements.ToList();
  var postDataAssignmentIndex = methodStatements.FindIndex(statement => AssignsToExpression(statement, "_fallbackOverrides.PostData"));
  var insertionIndex = postDataAssignmentIndex >= 0 ? postDataAssignmentIndex + 1 : methodStatements.Count;
  var triviaSource = postDataAssignmentIndex >= 0 ? methodStatements[postDataAssignmentIndex] : methodStatements.LastOrDefault();

  var patchrightInitScriptAssignment = SyntaxFactory.ParseStatement("_fallbackOverrides.PatchrightInitScript = overrides?.PatchrightInitScript ?? _fallbackOverrides.PatchrightInitScript;");
  if (triviaSource is not null)
  {
    patchrightInitScriptAssignment = patchrightInitScriptAssignment.WithTriviaFrom(triviaSource);
  }

  methodStatements.Insert(insertionIndex, patchrightInitScriptAssignment);

  var newMethodBody = SyntaxFactory.Block(methodStatements)
    .WithOpenBraceToken(applyFallbackOverridesMethod.Body.OpenBraceToken)
    .WithCloseBraceToken(applyFallbackOverridesMethod.Body.CloseBraceToken);

  root = root.ReplaceNode(requestClass, requestClass.ReplaceNode(applyFallbackOverridesMethod, applyFallbackOverridesMethod.WithBody(newMethodBody)));

  return root.ToFullString();
}

// Method to send Patchright's init-script marker to the patched driver during route continuation.
static string AddPatchrightInitScriptToRouteContinueMessage(string code)
{
  var tree = CSharpSyntaxTree.ParseText(code);
  var root = tree.GetRoot();
  var lineEndingStyle = DetectLineEndingStyle(root);
  var routeClass = root.GetClass("Route");
  var innerContinueMethod = routeClass.GetMethods("InnerContinueAsync").First();

  var dictionaryCreation = innerContinueMethod.DescendantNodes()
    .OfType<ObjectCreationExpressionSyntax>()
    .FirstOrDefault(oc =>
      oc.Type is GenericNameSyntax gns &&
      gns.Identifier.Text == "Dictionary" &&
      oc.Initializer is not null);

  if (dictionaryCreation?.Initializer is null)
  {
    return root.ToFullString();
  }

  var initializer = dictionaryCreation.Initializer;
  var expressions = initializer.Expressions;

  if (expressions.Any(expression => IsDictionaryEntryWithKey(expression, "patchrightInitScript")))
  {
    return root.ToFullString();
  }

  var newEntry = CreateDictionaryAssignment("patchrightInitScript", "options.PatchrightInitScript == true ? true : null");

  if (expressions.Count > 0)
  {
    newEntry = newEntry.WithTriviaFrom(expressions.Last());
  }

  var newExpressions = expressions.Add(newEntry);
  var newSeparatedList = SyntaxFactory.SeparatedList(
    newExpressions,
    expressions.GetSeparators().Append(SyntaxFactory.Token(SyntaxKind.CommaToken).WithTrailingTrivia(lineEndingStyle)));
  var newInitializer = initializer.WithExpressions(newSeparatedList);
  var newDictionaryCreation = dictionaryCreation.WithInitializer(newInitializer);

  root = root.ReplaceNode(routeClass, routeClass.ReplaceNode(dictionaryCreation, newDictionaryCreation));

  return root.ToFullString();
}

// Method to update already-injected Patchright fallback calls from URL rewriting to the init-script marker.
static string UsePatchrightInitScriptFallbackOption(string code, string className)
{
  var tree = CSharpSyntaxTree.ParseText(code);
  var root = tree.GetRoot();
  var targetClass = root.GetClass(className);
  var installInjectRouteMethod = targetClass.GetMethods("InstallInjectRouteAsync").FirstOrDefault();

  if (installInjectRouteMethod is null)
  {
    return root.ToFullString();
  }

  while (true)
  {
    targetClass = root.GetClass(className);
    installInjectRouteMethod = targetClass.GetMethods("InstallInjectRouteAsync").FirstOrDefault();

    if (installInjectRouteMethod is null)
    {
      return root.ToFullString();
    }

    var urlAssignment = installInjectRouteMethod.DescendantNodes()
      .OfType<ObjectCreationExpressionSyntax>()
      .Where(IsRouteFallbackOptionsObjectCreation)
      .SelectMany(oc => oc.Initializer?.Expressions.OfType<AssignmentExpressionSyntax>() ?? Enumerable.Empty<AssignmentExpressionSyntax>())
      .FirstOrDefault(assignment =>
        assignment.Left is IdentifierNameSyntax identifierName &&
        identifierName.Identifier.Text == "Url" &&
        assignment.Right.ToFullString().Contains("patchright-init-script-inject.internal"));

    if (urlAssignment is null)
    {
      return root.ToFullString();
    }

    var patchrightInitScriptAssignment = SyntaxFactory.AssignmentExpression(
      SyntaxKind.SimpleAssignmentExpression,
      SyntaxFactory.IdentifierName("PatchrightInitScript"),
      SyntaxFactory.LiteralExpression(SyntaxKind.TrueLiteralExpression))
      .WithOperatorToken(
        SyntaxFactory.Token(SyntaxKind.EqualsToken)
          .WithLeadingTrivia(SyntaxFactory.Space)
          .WithTrailingTrivia(SyntaxFactory.Space))
      .WithTriviaFrom(urlAssignment);

    root = root.ReplaceNode(targetClass, targetClass.ReplaceNode(urlAssignment, patchrightInitScriptAssignment));
  }
}

// Method to add FocusControl property and clone statement to options classes.
static string AddFocusControlToOptionsClass(string code, string className)
{
  var tree = CSharpSyntaxTree.ParseText(code);
  var root = tree.GetRoot();
  var lineEndingStyle = DetectLineEndingStyle(root);
  var optionsClass = root.GetClass(className);

  var focusControlPropertyExists = optionsClass.Members
    .OfType<PropertyDeclarationSyntax>()
    .Any(p => p.Identifier.Text == "FocusControl");

  if (!focusControlPropertyExists)
  {
    var indentation = optionsClass.Members.First().GetIndentation();

    // Create the FocusControl property with JsonPropertyName attribute.
    var focusControlProperty = SyntaxFactory.ParseMemberDeclaration("""
          [JsonPropertyName("focusControl")]
          public bool? FocusControl { get; set; }
          """)!
      .WithFullIndentation(indentation, lineEndingStyle)
      .WithLeadingTrivia(SyntaxFactory.TriviaList().Add(lineEndingStyle).AddRange(indentation))
      .WithTrailingTrivia(lineEndingStyle);

    root = root.ReplaceNode(optionsClass, optionsClass.AddMembers(focusControlProperty));

    // Get the class again from the new root.
    optionsClass = root.GetClass(className);

    // Find the copy constructor (constructor with single parameter matching the class name).
    var copyConstructor = optionsClass.Members
      .OfType<ConstructorDeclarationSyntax>()
      .FirstOrDefault(c =>
        c.ParameterList.Parameters.Count == 1 &&
        c.ParameterList.Parameters[0].Type is IdentifierNameSyntax typeName &&
        typeName.Identifier.Text == className);

    if (copyConstructor?.Body is not null)
    {
      var constructorStatements = copyConstructor.Body.Statements.ToList();

      // Create the FocusControl assignment statement.
      var focusControlAssignment = SyntaxFactory.ParseStatement("FocusControl = clone.FocusControl;").WithTriviaFrom(constructorStatements[^1]);

      constructorStatements.Insert(constructorStatements.Count, focusControlAssignment);

      var newConstructorBody = SyntaxFactory.Block(constructorStatements)
        .WithOpenBraceToken(copyConstructor.Body.OpenBraceToken)
        .WithCloseBraceToken(copyConstructor.Body.CloseBraceToken);

      root = root.ReplaceNode(optionsClass, optionsClass.ReplaceNode(copyConstructor, copyConstructor.WithBody(newConstructorBody)));
    }
  }

  return root.ToFullString();
}

// Method to add a dictionary entry to the first Dictionary initialization found in a method.
// Supports both collection initializer syntax and object initializer syntax.
static string AddDictionaryEntryToMethod(string code, string className, IEnumerable<string> methodNames, string key, string value)
{
  var tree = CSharpSyntaxTree.ParseText(code);
  var root = tree.GetRoot();
  var lineEndingStyle = DetectLineEndingStyle(root);

  foreach (var methodName in methodNames)
  {
    var targetClass = root.GetClass(className);
    var targetMethod = targetClass.GetMethods(methodName).FirstOrDefault();

    if (targetMethod is null)
    {
      continue;
    }

    // Find the first dictionary creation in the method.
    var dictionaryCreation = targetMethod.DescendantNodes()
      .OfType<ObjectCreationExpressionSyntax>()
      .FirstOrDefault(oc =>
        oc.Type is GenericNameSyntax gns &&
        gns.Identifier.Text == "Dictionary" &&
        oc.Initializer is not null);

    if (dictionaryCreation?.Initializer is null)
    {
      continue;
    }

    var initializer = dictionaryCreation.Initializer;
    var expressions = initializer.Expressions;

    // Check if the key already exists.
    var keyExists = expressions.Any(expr =>
    {
      if (expr is AssignmentExpressionSyntax assignment &&
          assignment.Left is ImplicitElementAccessSyntax elementAccess)
      {
        var arg = elementAccess.ArgumentList.Arguments.FirstOrDefault();
        return arg?.Expression is LiteralExpressionSyntax literal &&
               literal.Token.ValueText == key;
      }
      else if (expr is InitializerExpressionSyntax initExpr &&
               initExpr.Expressions.Count == 2 &&
               initExpr.Expressions[0] is LiteralExpressionSyntax literal)
      {
        return literal.Token.ValueText == key;
      }

      return false;
    });

    if (keyExists)
    {
      continue;
    }

    // Determine which syntax style is being used.
    var firstExpression = expressions.FirstOrDefault();
    var isImplicitElementAccess = firstExpression is AssignmentExpressionSyntax assignment && assignment.Left is ImplicitElementAccessSyntax;

    ExpressionSyntax newEntry;

    if (isImplicitElementAccess)
    {
      // New syntax: ["key"] = value
      newEntry = SyntaxFactory.AssignmentExpression(
        SyntaxKind.SimpleAssignmentExpression,
        SyntaxFactory.ImplicitElementAccess(
          SyntaxFactory.BracketedArgumentList(
            SyntaxFactory.SingletonSeparatedList(
              SyntaxFactory.Argument(
                SyntaxFactory.LiteralExpression(
                  SyntaxKind.StringLiteralExpression,
                  SyntaxFactory.Literal(key)))))),
        SyntaxFactory.ParseExpression(value))
        .WithOperatorToken(
          SyntaxFactory.Token(SyntaxKind.EqualsToken)
            .WithLeadingTrivia(SyntaxFactory.Space)
            .WithTrailingTrivia(SyntaxFactory.Space));
    }
    else
    {
      // Old syntax: { "key", value }
      newEntry = SyntaxFactory.InitializerExpression(
        SyntaxKind.ComplexElementInitializerExpression,
        SyntaxFactory.SeparatedList(
        [
          SyntaxFactory.LiteralExpression(
              SyntaxKind.StringLiteralExpression,
              SyntaxFactory.Literal(key)
                .WithLeadingTrivia(SyntaxFactory.Space)),
            SyntaxFactory.ParseExpression(value)
              .WithLeadingTrivia(SyntaxFactory.Space)
              .WithTrailingTrivia(SyntaxFactory.Space)
        ]));
    }

    // Insert the new entry at the beginning.
    var newExpressions = expressions.Insert(0, newEntry.WithTriviaFrom(firstExpression!));

    // Build new separators list: insert a comma after the new entry, keep all existing separators.
    var oldSeparators = expressions.GetSeparators().ToList();
    var newSeparators = new List<SyntaxToken> { SyntaxFactory.Token(SyntaxKind.CommaToken).WithTrailingTrivia(lineEndingStyle) };
    newSeparators.AddRange(oldSeparators);

    var newSeparatedList = SyntaxFactory.SeparatedList(newExpressions, newSeparators);
    var newInitializer = initializer.WithExpressions(newSeparatedList);
    var newDictionaryCreation = dictionaryCreation.WithInitializer(newInitializer);


    root = root.ReplaceNode(targetClass, targetClass.ReplaceNode(dictionaryCreation, newDictionaryCreation));
  }

  return root.ToFullString();
}

static bool AssignsToIdentifier(StatementSyntax statement, string identifierName)
  => statement is ExpressionStatementSyntax { Expression: AssignmentExpressionSyntax assignment } &&
     assignment.Left is IdentifierNameSyntax leftIdentifier &&
     leftIdentifier.Identifier.Text == identifierName;

static bool AssignsToExpression(StatementSyntax statement, string leftExpression)
  => statement is ExpressionStatementSyntax { Expression: AssignmentExpressionSyntax assignment } &&
     assignment.Left.ToString() == leftExpression;

static bool IsDictionaryEntryWithKey(ExpressionSyntax expression, string key)
{
  if (expression is AssignmentExpressionSyntax assignment &&
      assignment.Left is ImplicitElementAccessSyntax elementAccess)
  {
    var arg = elementAccess.ArgumentList.Arguments.FirstOrDefault();
    return arg?.Expression is LiteralExpressionSyntax literal &&
           literal.Token.ValueText == key;
  }

  if (expression is InitializerExpressionSyntax initExpr &&
      initExpr.Expressions.Count == 2 &&
      initExpr.Expressions[0] is LiteralExpressionSyntax oldStyleLiteral)
  {
    return oldStyleLiteral.Token.ValueText == key;
  }

  return false;
}

static AssignmentExpressionSyntax CreateDictionaryAssignment(string key, string value)
  => SyntaxFactory.AssignmentExpression(
    SyntaxKind.SimpleAssignmentExpression,
    SyntaxFactory.ImplicitElementAccess(
      SyntaxFactory.BracketedArgumentList(
        SyntaxFactory.SingletonSeparatedList(
          SyntaxFactory.Argument(
            SyntaxFactory.LiteralExpression(
              SyntaxKind.StringLiteralExpression,
              SyntaxFactory.Literal(key)))))),
    SyntaxFactory.ParseExpression(value))
    .WithOperatorToken(
      SyntaxFactory.Token(SyntaxKind.EqualsToken)
        .WithLeadingTrivia(SyntaxFactory.Space)
        .WithTrailingTrivia(SyntaxFactory.Space));

static bool IsRouteFallbackOptionsObjectCreation(ObjectCreationExpressionSyntax objectCreation)
  => objectCreation.Type is IdentifierNameSyntax identifierName &&
     identifierName.Identifier.Text == "RouteFallbackOptions" &&
     objectCreation.Initializer is not null;

// Analyze the existing file's line ending style to keep formatting consistent.
static SyntaxTrivia DetectLineEndingStyle(SyntaxNode root)
{
  var endOfLineTrivia = root.DescendantTrivia().FirstOrDefault(t => t.IsKind(SyntaxKind.EndOfLineTrivia));

  if (endOfLineTrivia != default)
  {
    return endOfLineTrivia.ToString() == "\r\n" ? SyntaxFactory.CarriageReturnLineFeed : SyntaxFactory.LineFeed;
  }

  // Use default if no line endings found.
  return SyntaxFactory.CarriageReturnLineFeed;
}

static class Extensions
{
  public static TypeDeclarationSyntax GetType(this SyntaxNode root, string typeName)
      => typeName.StartsWith('I') ? root.GetInterface(typeName) : root.GetClass(typeName);

  public static InterfaceDeclarationSyntax GetInterface(this SyntaxNode root, string interfaceName)
      => root.DescendantNodes()
          .OfType<InterfaceDeclarationSyntax>()
          .First(c => c.Identifier.Text == interfaceName);

  public static ClassDeclarationSyntax GetClass(this SyntaxNode root, string className)
      => root.DescendantNodes()
          .OfType<ClassDeclarationSyntax>()
          .First(c => c.Identifier.Text == className);

  public static IEnumerable<MethodDeclarationSyntax> GetMethods(this SyntaxNode @class, string methodName)
      => @class.DescendantNodes()
          .OfType<MethodDeclarationSyntax>()
          .Where(c => c.Identifier.Text == methodName);

  public static SyntaxTriviaList GetIndentation(this SyntaxNode node)
  {
    var leadingTrivia = node.GetLeadingTrivia();

    // Find the last whitespace trivia (which is typically the indentation)
    var lastWhitespace = leadingTrivia
      .Reverse()
      .FirstOrDefault(t => t.IsKind(SyntaxKind.WhitespaceTrivia));

    return lastWhitespace != default
      ? SyntaxFactory.TriviaList(lastWhitespace)
      : SyntaxFactory.TriviaList(SyntaxFactory.Whitespace("        "));
  }

  public static MemberDeclarationSyntax WithFullIndentation(this MemberDeclarationSyntax member, SyntaxTriviaList indentation, SyntaxTrivia lineEndingStyle)
  {
    var lines = member.ToFullString().Split(["\r\n", "\r", "\n"], StringSplitOptions.None);
    var indentString = indentation.ToString();

    // Find the minimum indentation of non-empty lines (this is the base indentation to remove).
    var nonEmptyLines = lines.Where(line => !string.IsNullOrWhiteSpace(line)).ToList();
    var minIndent = nonEmptyLines.Count != 0 ? nonEmptyLines.Min(line => line.Length - line.TrimStart().Length) : 0;

    // Indent all lines: remove the base indentation, then add the target indentation.
    var indentedLines = lines.Select(line =>
    {
      // Do not change empty lines.
      if (string.IsNullOrWhiteSpace(line))
      {
        return string.Empty;
      }

      // Remove the minimum indentation (the relative base), then add our target indentation.
      var trimmedLine = line.Length >= minIndent ? line[minIndent..] : line.TrimStart();
      return indentString + trimmedLine;
    });

    var indentedCode = string.Join(lineEndingStyle.ToString(), indentedLines);

    return SyntaxFactory.ParseMemberDeclaration(indentedCode)!;
  }
}
