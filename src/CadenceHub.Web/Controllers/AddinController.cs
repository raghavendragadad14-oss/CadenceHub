using System.Security.Cryptography;
using System.Text;
using CadenceHub.Infrastructure.Api;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CadenceHub.Web.Controllers;

/// <summary>
/// The Outlook add-in: its manifest (what Outlook installs), the panel Outlook shows beside an email,
/// and the one-time connect window that gives the panel its own key.
/// </summary>
[Route("addin")]
public class AddinController(ApiKeyService keys) : AppController
{
    /// <summary>How to install it, for the signed-in user.</summary>
    [HttpGet("")]
    public IActionResult Index()
    {
        ViewData["Title"] = "Outlook add-in";
        ViewData["BaseUrl"] = BaseUrl;
        ViewData["Https"] = Request.IsHttps;
        return View();
    }

    /// <summary>The add-in manifest, with this server's address filled in. Outlook only accepts https addresses.</summary>
    [HttpGet("manifest.xml"), AllowAnonymous]
    public IActionResult Manifest(bool download = false)
    {
        var xml = ManifestXml(BaseUrl);
        if (download) Response.Headers.ContentDisposition = "attachment; filename=cadencehub-outlook-manifest.xml";
        return Content(xml, "application/xml", Encoding.UTF8);
    }

    /// <summary>The panel itself. Static: it signs its API calls with the key from the connect window.</summary>
    [HttpGet("taskpane"), AllowAnonymous]
    public IActionResult Taskpane()
    {
        Response.Headers.CacheControl = "no-cache";
        return View();
    }

    /// <summary>Opened by the panel in a pop-up window; the user signs in here if needed.</summary>
    [HttpGet("connect")]
    public IActionResult Connect()
    {
        ViewData["Title"] = "Connect Outlook";
        return View();
    }

    [HttpPost("connect")]
    public async Task<IActionResult> ConnectConfirmed()
    {
        var secret = await keys.CreateOutlookAddInKeyAsync(UserId);
        Response.Headers.CacheControl = "no-store";
        ViewData["Title"] = "Connected";
        return View("Connected", secret);
    }

    private string BaseUrl => $"{Request.Scheme}://{Request.Host}";

    public static string ManifestXml(string baseUrl)
    {
        // One id per server address, so a local copy and the live site can both be installed.
        var id = new Guid(MD5.HashData(Encoding.UTF8.GetBytes("cadencehub-outlook:" + baseUrl.ToLowerInvariant())));
        var b = System.Security.SecurityElement.Escape(baseUrl);
        return $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <OfficeApp xmlns="http://schemas.microsoft.com/office/appforoffice/1.1"
                       xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance"
                       xmlns:bt="http://schemas.microsoft.com/office/officeappbasictypes/1.0"
                       xmlns:mailappor="http://schemas.microsoft.com/office/mailappversionoverrides/1.0"
                       xsi:type="MailApp">
              <Id>{id}</Id>
              <Version>1.0.0.0</Version>
              <ProviderName>CadenceHub</ProviderName>
              <DefaultLocale>en-US</DefaultLocale>
              <DisplayName DefaultValue="CadenceHub" />
              <Description DefaultValue="See whether the person you're emailing is in a cadence, add them to one, and share your booking link." />
              <IconUrl DefaultValue="{b}/addin/icon-64.png" />
              <HighResolutionIconUrl DefaultValue="{b}/addin/icon-128.png" />
              <SupportUrl DefaultValue="{b}/addin" />
              <AppDomains>
                <AppDomain>{b}</AppDomain>
              </AppDomains>
              <Hosts>
                <Host Name="Mailbox" />
              </Hosts>
              <Requirements>
                <Sets>
                  <Set Name="Mailbox" MinVersion="1.1" />
                </Sets>
              </Requirements>
              <FormSettings>
                <Form xsi:type="ItemRead">
                  <DesktopSettings>
                    <SourceLocation DefaultValue="{b}/addin/taskpane" />
                    <RequestedHeight>450</RequestedHeight>
                  </DesktopSettings>
                </Form>
                <Form xsi:type="ItemEdit">
                  <DesktopSettings>
                    <SourceLocation DefaultValue="{b}/addin/taskpane" />
                  </DesktopSettings>
                </Form>
              </FormSettings>
              <Permissions>ReadWriteItem</Permissions>
              <Rule xsi:type="RuleCollection" Mode="Or">
                <Rule xsi:type="ItemIs" ItemType="Message" FormType="Read" />
                <Rule xsi:type="ItemIs" ItemType="Message" FormType="Edit" />
              </Rule>
              <DisableEntityHighlighting>false</DisableEntityHighlighting>
              <VersionOverrides xmlns="http://schemas.microsoft.com/office/mailappversionoverrides" xsi:type="VersionOverridesV1_0">
                <Requirements>
                  <bt:Sets DefaultMinVersion="1.3">
                    <bt:Set Name="Mailbox" />
                  </bt:Sets>
                </Requirements>
                <Hosts>
                  <Host xsi:type="MailHost">
                    <DesktopFormFactor>
                      <ExtensionPoint xsi:type="MessageReadCommandSurface">
                        <OfficeTab id="TabDefault">
                          <Group id="chReadGroup">
                            <Label resid="GroupLabel" />
                            <Control xsi:type="Button" id="chReadButton">
                              <Label resid="ButtonLabel" />
                              <Supertip>
                                <Title resid="ButtonLabel" />
                                <Description resid="ButtonTip" />
                              </Supertip>
                              <Icon>
                                <bt:Image size="16" resid="Icon16" />
                                <bt:Image size="32" resid="Icon32" />
                                <bt:Image size="80" resid="Icon80" />
                              </Icon>
                              <Action xsi:type="ShowTaskpane">
                                <SourceLocation resid="TaskpaneUrl" />
                              </Action>
                            </Control>
                          </Group>
                        </OfficeTab>
                      </ExtensionPoint>
                      <ExtensionPoint xsi:type="MessageComposeCommandSurface">
                        <OfficeTab id="TabDefault">
                          <Group id="chComposeGroup">
                            <Label resid="GroupLabel" />
                            <Control xsi:type="Button" id="chComposeButton">
                              <Label resid="ButtonLabel" />
                              <Supertip>
                                <Title resid="ButtonLabel" />
                                <Description resid="ButtonTip" />
                              </Supertip>
                              <Icon>
                                <bt:Image size="16" resid="Icon16" />
                                <bt:Image size="32" resid="Icon32" />
                                <bt:Image size="80" resid="Icon80" />
                              </Icon>
                              <Action xsi:type="ShowTaskpane">
                                <SourceLocation resid="TaskpaneUrl" />
                              </Action>
                            </Control>
                          </Group>
                        </OfficeTab>
                      </ExtensionPoint>
                    </DesktopFormFactor>
                  </Host>
                </Hosts>
                <Resources>
                  <bt:Images>
                    <bt:Image id="Icon16" DefaultValue="{b}/addin/icon-16.png" />
                    <bt:Image id="Icon32" DefaultValue="{b}/addin/icon-32.png" />
                    <bt:Image id="Icon80" DefaultValue="{b}/addin/icon-80.png" />
                  </bt:Images>
                  <bt:Urls>
                    <bt:Url id="TaskpaneUrl" DefaultValue="{b}/addin/taskpane" />
                  </bt:Urls>
                  <bt:ShortStrings>
                    <bt:String id="GroupLabel" DefaultValue="CadenceHub" />
                    <bt:String id="ButtonLabel" DefaultValue="CadenceHub" />
                  </bt:ShortStrings>
                  <bt:LongStrings>
                    <bt:String id="ButtonTip" DefaultValue="See this person's cadence in CadenceHub, add them to one, or insert your booking link." />
                  </bt:LongStrings>
                </Resources>
              </VersionOverrides>
            </OfficeApp>
            """;
    }
}
