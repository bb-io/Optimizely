# Blackbird.io Optimizely

Blackbird is the new automation backbone for the language technology industry. Blackbird provides enterprise-scale automation and orchestration with a simple no-code/low-code platform. Blackbird enables ambitious organizations to identify, vet and automate as many processes as possible. Not just localization workflows, but any business and IT process. This repository represents an application that is deployable on Blackbird and usable inside the workflow editor.

## Introduction

<!-- begin docs -->

Optimizely Content Management System (CMS) is a digital experience platform for managing multilingual website content. This app connects Blackbird to the Optimizely CMS Management API so you can search content, export localizable fields into a Blackbird-compatible HTML file, translate that file in a TMS, and upload the translated result back to Optimizely.

## Before setting up

Before you connect the app, make sure that:

- Your Optimizely instance is reachable from Blackbird.
- You have a username/password that can access the CMS management API.
- You have a **Client ID** and **Client secret** registered in Optimizely (see below).
- The languages you want to update already exist in the Optimizely site configuration.

### Where do the Client ID and Client secret come from?

Unlike many services, Optimizely does **not** give you a Client ID and Client secret from a settings page. Instead, a developer with access to your Optimizely solution **defines these values themselves** when registering an API client in the application's startup code. Think of it as creating a dedicated "login" that Blackbird (and only Blackbird) will use to talk to your CMS.

So the Client ID and Client secret are simply two values your team chooses and registers in Optimizely. The Client ID is a readable name (for example `blackbird-integration`), and the Client secret is a long, random, secret string — treat it like a password.

To register them, your developer adds an OpenID Connect application during service configuration (usually in `Startup.cs`). The Content Management API must also be enabled and pointed at the OpenID Connect authentication scheme. A minimal example:

```csharp
public void ConfigureServices(IServiceCollection services)
{
    // ... existing CMS / MVC setup ...

    // 0. Local CMS accounts (ASP.NET Identity) must stay registered — the
    //    token endpoint used by this app depends on it. Keep this line even
    //    if your editors sign in through Opti ID.
    services.AddCmsAspNetIdentity<ApplicationUser>();

    // 1. Enable the APIs this app uses and tell them to authenticate
    //    using OpenID Connect bearer tokens.
    services.AddContentManagementApi(
        OpenIDConnectOptionsDefaults.AuthenticationScheme);

    services.AddContentDeliveryApi(
        OpenIDConnectOptionsDefaults.AuthenticationScheme,
        options => options.SiteDefinitionApiEnabled = true); // required by "Search content" and "Search languages"

    // 2. Configure OpenID Connect and register the Blackbird client.
    services.AddOpenIDConnect<ApplicationUser>(
        useDevelopmentCertificate: true,   // dev only; use real certificates in production
        signingCertificate: null,
        encryptionCertificate: null,
        createSchema: true,
        options =>
        {
            // Local/dev only — keep RequireHttps = true in production.
            options.RequireHttps = false;

            // These two values are your Client ID and Client secret.
            options.Applications.Add(new OpenIDConnectApplication
            {
                ClientId = "blackbird-integration", // `blackbird-integration` -> this is just an example; you can choose any name
                ClientSecret = "replace-with-a-long-random-secret",
                Scopes =
                {
                    "openid",
                    "offline_access",
                    "profile",
                    "email",
                    "roles",
                    ContentManagementApiOptionsDefaults.Scope, // allows content management
                }
            });

            // Only needed for the "Username & password" connection type.
            // If you use the "Client credentials" connection type, remove this line.
            options.AllowResourceOwnerPasswordFlow = true;
        });
}
```

#### Extra step for the "Client credentials" connection type

With client credentials the app authenticates as an *application*, not as a user, so the token Optimizely issues carries no editor roles. Any Content Management API call the app makes will then fail with **`403 Forbidden`** (`detail: "Forbidden"`) — the token authenticates fine, but the ACL check on the target content item rejects the principal because it has no editor role.

Fixing this reliably requires the editor roles to be **inside the issued JWT itself**. Adding a runtime `IClaimsTransformation` on its own is **not enough**: OpenIddict re-decodes the bearer token into a fresh `ClaimsIdentity` on every `AuthenticateAsync` call in the pipeline, so mutations from one auth pass do not survive to the ACL check performed inside the Content Management API controller.

The fix is a small OpenIddict server-event handler that runs during token issuance, between `PrepareAccessTokenPrincipal` (where OpenIddict clones the sign-in principal into `AccessTokenPrincipal`) and `GenerateIdentityModelAccessToken` (where that principal is serialized into the JWT). Claims added there end up embedded in the token itself, so every subsequent request already carries them and the Content Management API's ACL evaluator grants access.

##### 1. Add the OpenIddict handler

Create a small handler class that injects the editor role claims for the client-credentials grant:

```csharp
using System.Security.Claims;
using Microsoft.Extensions.Logging;
using OpenIddict.Abstractions;
using OpenIddict.Server;

public sealed class BlackbirdClientCredentialsRolesEnricher
    : IOpenIddictServerHandler<OpenIddictServerEvents.ProcessSignInContext>
{
    // Emitted under three claim types so role checks work regardless of which
    // one a consumer inspects: ASP.NET Identity's ClaimTypes.Role, the OIDC
    // standard "role", and the Azure AD-style "roles".
    private static readonly string[] RoleClaimTypes =
    [
        ClaimTypes.Role,
        "role",
        "roles",
    ];

    // Default EPiServer editor roles. "Administrators" is included so the
    // token also works against content trees that use it in the ACL.
    private static readonly string[] EditorRoles =
    [
        "Administrators",
        "WebEditors",
        "WebAdmins",
        "CmsEditors",
        "CmsAdmins",
    ];

    // Runs after AccessTokenPrincipal is built (PrepareAccessTokenPrincipal)
    // but before the JWT is serialized (GenerateIdentityModelAccessToken).
    public static OpenIddictServerHandlerDescriptor Descriptor { get; } =
        OpenIddictServerHandlerDescriptor
            .CreateBuilder<OpenIddictServerEvents.ProcessSignInContext>()
            .UseSingletonHandler<BlackbirdClientCredentialsRolesEnricher>()
            .SetOrder(OpenIddictServerHandlers.PrepareAccessTokenPrincipal.Descriptor.Order + 500)
            .SetType(OpenIddictServerHandlerType.Custom)
            .Build();

    private readonly ILogger<BlackbirdClientCredentialsRolesEnricher> _logger;

    public BlackbirdClientCredentialsRolesEnricher(
        ILogger<BlackbirdClientCredentialsRolesEnricher> logger)
    {
        _logger = logger;
    }

    public ValueTask HandleAsync(OpenIddictServerEvents.ProcessSignInContext context)
    {
        // Only touch client_credentials tokens; leave user tokens alone.
        if (context.Request?.GrantType != OpenIddictConstants.GrantTypes.ClientCredentials)
            return default;

        if (context.AccessTokenPrincipal?.Identity is not ClaimsIdentity identity)
            return default;

        // Optional: scope this to the Blackbird client only. Comment out to
        // apply to every client_credentials application you register.
        if (context.Request.ClientId != "blackbird-integration")
            return default;

        foreach (var role in EditorRoles)
        {
            foreach (var claimType in RoleClaimTypes)
            {
                if (context.AccessTokenPrincipal.HasClaim(claimType, role))
                    continue;

                identity.AddClaim(new Claim(claimType, role));
            }
        }

        _logger.LogInformation(
            "Blackbird: injected editor roles into client_credentials token for client={ClientId}",
            context.Request.ClientId);

        return default;
    }
}
```

##### 2. Register the handler in `ConfigureServices`

Wire the handler up alongside your existing OpenIddict configuration:

```csharp
services.AddOpenIddict()
    .AddServer(builder =>
        builder.AddEventHandler(BlackbirdClientCredentialsRolesEnricher.Descriptor));
```

That is the only registration required. `UseSingletonHandler<T>()` in the descriptor already registers the handler as a singleton in the DI container, so you do **not** need a separate `services.AddSingleton<...>()` call.

##### 3. Confirm the roles work with your ACLs

The five roles injected above (`Administrators`, `WebEditors`, `WebAdmins`, `CmsEditors`, `CmsAdmins`) cover the default EPiServer editor roles used by the Alloy sample and most standard installations. In the CMS admin UI (**Admin → Access Rights**), verify that at least one of those roles has **Read, Create, Change, and Publish** on the content tree Blackbird will translate (and that the permissions apply to sub-items). No further ACL changes are needed if your site already uses these default roles.

If your installation uses a custom editor role name instead, either add that name to `EditorRoles` in the handler above, or grant one of the default roles the required permissions on the target content tree.

##### Why not just use `IClaimsTransformation`?

A runtime `IClaimsTransformation` looks like the obvious fix — decorate the principal with role claims when it is authenticated — but it is unreliable for the Content Management API. Inside the request pipeline, EPiServer re-authenticates the bearer token multiple times (once for the endpoint's authorization policy, and again when the controller reads the current principal). Each `AuthenticateAsync` call re-parses the JWT into a fresh `ClaimsIdentity`, so a claim added on one pass is not guaranteed to be present on the pass the ACL evaluator actually inspects — you get intermittent `403`s. Baking the roles into the JWT during token issuance sidesteps all of this: every downstream authenticate produces an identity with the roles already on it.

#### Values to hand over to Blackbird

After deploying this change, give Blackbird:

- `Base URL` → your Optimizely instance URL
- `Client ID` → the `ClientId` you set above (`blackbird-integration`)
- `Client secret` → the `ClientSecret` you set above
- `Username` / `Password` → only for the "Username & password" connection type: a CMS account that is allowed to use the management API

> **Note:** the exact property names can vary slightly between versions of the `EPiServer.OpenIDConnect` and `EPiServer.ContentManagementApi` packages, so adjust to match your installed version. Keep the Client secret out of source control (use environment variables or a secret store).

### Does this app work if my Optimizely uses Opti ID?

Yes. Opti ID is Optimizely's single sign-on for **people** — it changes how your editors log in to the CMS in the browser, but it does not provide credentials for integrations like Blackbird, and nothing about it needs to change.

If your instance uses Opti ID, keep the following in mind:

- You cannot connect Blackbird with an Opti ID account. Opti ID has no application (machine-to-machine) login, so the app authenticates against the CMS API directly, using the Client ID and Client secret registration described above. Nothing is configured in Opti ID or its Admin Center.
- Editors who sign in through Opti ID usually stop having local CMS passwords, so use the **Client credentials** connection type (see _Connecting_ below). It only needs the Base URL, Client ID, and Client secret — no CMS username or password. You must also apply the OpenIddict handler shown in the "Extra step for the Client credentials connection type" section above; without it, every Content Management API call will fail with `403 Forbidden`.
- Opti ID must not be your site's only authentication method (your developer should register it with `useAsDefault: false`, which is the standard setup), so the API login endpoint this app uses stays available.

In short: Opti ID handles your editors, this app keeps using the classic API credentials — the two work side by side.

## Connecting

The app offers three connection types. Pick the one that matches your Optimizely setup:

- **Username & password** — the app signs in as a CMS user. Use this when your instance has local CMS accounts (ASP.NET Identity).
- **Client credentials** — the app signs in as an application, with no user account. Use this when your editors log in through Opti ID or another SSO and local CMS passwords are not available. Your developer's registration must include the Content Management API scope (as in the example above), and the OpenIddict handler from the "Extra step for the Client credentials connection type" section must be installed so the issued token carries editor roles — otherwise every content operation fails with `403 Forbidden`. The `AllowResourceOwnerPasswordFlow` line is not needed for this type.
- **Client credentials with custom scopes** — the same application login as _Client credentials_, but you decide which scopes are requested from the token endpoint instead of the default `epi_content_management`. Use this when your Optimizely registration exposes the management API under different or additional scopes. Enter them separated by spaces or commas.

1. Navigate to Apps and search for `Optimizely`.
2. Click _Add connection_.
3. Name the connection for future reference.
4. Choose the connection type and fill in the fields:
   - _Username & password_: `Base URL` (for example `https://localhost:5000`), `Client ID`, `Client secret`, `Username`, `Password`
   - _Client credentials_: `Base URL`, `Client ID`, `Client secret`
   - _Client credentials with custom scopes_: `Base URL`, `Client ID`, `Client secret`, `Scopes`
5. Save the connection.

The app validates the connection by requesting an access token from `/api/episerver/connect/token`.

## Actions

### Content

- **Analyze content structure** accepts an array of **Content IDs** and returns field lists plus a JSON discovery report. Map the IDs from an earlier step or enter them manually. Use provider-qualified IDs such as `65__CatalogContent` for Commerce. The action reads content without changing it. Duplicate IDs are analyzed once.
- **Search content** walks the content tree below the selected root content ID and filters the returned nodes in memory by GUID, content type, name, category, locale, publish window, and publication status. You can also cap the traversal with `Max depth` and `Max results`.
- **Download content** downloads the selected content item from `/api/episerver/v3.0/contentmanagement/{contentId}` and converts the selected localizable fields into a Blackbird interoperable HTML file. You can also choose reference fields so the linked content entries are embedded into the exported file.
- **Get content original JSON** outputs the original JSON of the selected content item from `/api/episerver/v3.0/contentmanagement/{contentId}` as a JSON file. When reference fields are selected, the linked content entries are resolved the same way as in **Download content** and included in the output JSON; selected reference fields that are empty or not present on the content item or its referenced entries are skipped.
- **Upload content** accepts a translated `.html`, `.xlf`, or `.xliff` file and patches the selected language variant in Optimizely. Reference entries are updated after the main content item. If a reference update fails, the action returns a partial-failure result instead of throwing for the entire upload.

#### Analyzing multiple content items

**Reference discovery** defaults to **All content areas**. This follows nested content areas, including fields first encountered inside a block. **Selected fields** follows only the supplied **Reference fields** at each level. Include parent paths as well as child paths. **All references** also follows single references and reference lists, which may include assets, categories and other pages. **Excluded reference fields** and **Excluded providers** take precedence in every mode.

**Maximum reference depth** defaults to 10 levels below each root. **Maximum referenced items** defaults to 500 distinct IDs attempted per root. Zero restricts traversal to the roots. A cycle or repeated link is recorded without consuming another slot. Shared items are fetched once per requested ID and locale. A reference can be reached from several roots, so the sum of per-root counts can exceed the distinct count.

With **Locale** empty, each root uses its default language. If a reference is missing in the requested locale, the action tries its default version and flags any language mismatch. **Skip unavailable references** defaults to false. Enable it to report missing roots and references (HTTP 404 or 410) and continue. Authentication errors, HTML login responses, server failures and other API errors still fail the action.

Use **Discovery complete** and **Incomplete root IDs** to route partial scans for review. Completeness covers the requested scope. Intentional exclusions are counted separately. Missing items, malformed links, language mismatches and links left unvisited because of limits mark the affected roots incomplete. The report includes scan settings, root coverage, item IDs and types, every encountered link with its status, and field counts with example owner IDs.

**Localizable fields** includes empty text candidates. **Populated localizable fields** limits the list to paths with text. Review **Fields to review** for possible identifiers and settings. These classifications are inferred from the JSON and do not establish which fields Optimizely allows to vary by language. Root `name` is already exported by **Download content**. Selecting it explicitly would also export block names.

**Reference fields** lists all detected paths, even empty or excluded ones. **Followed reference fields** lists paths with resolved links. Check the per-root links before reusing a combined list in **Download content**, which requires each selected reference field to have entries somewhere in that root's tree.

### Images

- **Get content images** lists populated single image references on a page or block and in its nested content areas. Each entry in **Images** includes the owning **Content ID**, **Locale**, **Image field**, **Media ID**, **Media name** and **Image URL**. **Unique media IDs** lists each asset once.
- **Update content image** assigns an existing image to one **Image field** on an existing language version. Use the owning **Content ID** from discovery, the target **Locale** and the new **Media ID**. It can fill an empty field, skips an already assigned image and checks the saved reference after a change.

#### Localizing images

1. Call **Get content images** with the source ID and locale. Leave **Reference fields** empty to follow all content areas, or select areas such as `mainContentArea` to exclude independently translated blocks. **Maximum reference depth** defaults to 10. Set it to zero for the root alone. Discovery follows shared area links from the master language when omitted by the management API. Unavailable child items are skipped with a warning. Inline HTML images, reference lists and media placed directly in a content area are outside the scope of these actions.
2. Use **Download media** once per unique media ID, localize the file and use **Upload media** with a **Parent folder ID** to create a separate asset for each target language. On later runs, supply the localized **Media ID** to replace only that file. Overwriting the source media affects every use of it.
3. After **Upload content** has created the target page and block language versions, call **Update content image** for each matching placement. For example, if a page and a block reuse one source image, assign the same new media ID to the page's `pageImage` and the block's `image` using their respective content IDs.

For independent images per language, mark the image reference properties as `[CultureSpecific]` in the CMS model. Media files themselves are shared in CMS 12. The **Locale** input on a media upload does not create an independent image file for another language.

### Languages

- **Search languages** lists the languages available in the Optimizely site configuration. This is useful for validating language setup and for debugging localization flows.

## Feedback

Do you want to use this app or do you have feedback on our implementation? Reach out to us using the [established channels](https://www.blackbird.io/) or create an issue.

<!-- end docs -->
