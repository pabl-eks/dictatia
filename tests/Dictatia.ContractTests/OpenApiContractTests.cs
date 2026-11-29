using YamlDotNet.RepresentationModel;
using Xunit;

namespace Dictatia.ContractTests;

public sealed class OpenApiContractTests
{
    [Fact]
    public void Authoritative_contract_is_valid_and_contains_mvp002_authentication_operations()
    {
        var document = LoadContract();
        var paths = Assert.IsType<YamlMappingNode>(document[new YamlScalarNode("paths")]);

        Assert.Equal("3.1.0", document[new YamlScalarNode("openapi")]?.ToString());
        var info = Assert.IsType<YamlMappingNode>(document[new YamlScalarNode("info")]);
        Assert.Equal("Dictatia API", info[new YamlScalarNode("title")]?.ToString());
        Assert.Equal("1.0.0", info[new YamlScalarNode("version")]?.ToString());
        Assert.Contains(paths.Children.Keys, path => path.ToString() == "/health/live");
        Assert.Contains(paths.Children.Keys, path => path.ToString() == "/health/ready");
        foreach (var path in new[]
                 {
                     "/api/v1/auth/bootstrap/status",
                     "/api/v1/auth/csrf",
                     "/api/v1/auth/bootstrap",
                     "/api/v1/auth/login",
                     "/api/v1/auth/logout",
                     "/api/v1/auth/me"
                 })
        {
            Assert.Contains(paths.Children.Keys, candidate => candidate.ToString() == path);
        }
    }

    [Fact]
    public void Mvp0151_contract_exposes_only_supported_user_and_invitation_languages()
    {
        var document = LoadContract();
        var paths = Assert.IsType<YamlMappingNode>(document[new YamlScalarNode("paths")]);
        var components = Assert.IsType<YamlMappingNode>(document[new YamlScalarNode("components")]);
        var schemas = Assert.IsType<YamlMappingNode>(components[new YamlScalarNode("schemas")]);

        var update = Mapping(Mapping(paths, "/api/v1/auth/preferred-language"), "put");
        Assert.Equal("updatePreferredLanguage", Scalar(update, "operationId"));
        Assert.Contains(Sequence(update, "parameters").Children,
            parameter => Scalar(Assert.IsType<YamlMappingNode>(parameter), "$ref") == "#/components/parameters/CsrfHeader");
        Assert.Contains(Sequence(update, "security").Children,
            security => Assert.IsType<YamlMappingNode>(security).Children.Keys.Any(key => key.ToString() == "cookieAuth"));
        Assert.DoesNotContain(Sequence(update, "security").Children,
            security => Assert.IsType<YamlMappingNode>(security).Children.Keys.Any(key => key.ToString() == "bearerAuth"));

        var languages = Sequence(Mapping(schemas, "PreferredLanguage"), "enum").Children.Select(value => value.ToString()).ToArray();
        Assert.Equal(new[] { "en", "es-ES" }, languages);

        var authenticatedUser = Mapping(schemas, "AuthenticatedUser");
        Assert.Contains("preferredLanguage", Sequence(authenticatedUser, "required").Children.Select(value => value.ToString()));
        var invitation = Mapping(schemas, "CreateInvitationRequest");
        Assert.Contains(Mapping(invitation, "properties").Children.Keys, key => key.ToString() == "preferredLanguage");
        var invitationLanguage = Sequence(Mapping(Mapping(invitation, "properties"), "preferredLanguage"), "oneOf");
        Assert.Contains(invitationLanguage.Children, item => Scalar(Assert.IsType<YamlMappingNode>(item), "type") == "null");
    }

    [Fact]
    public void Mvp0152_demo_seed_is_admin_cookie_only_idempotent_and_customer_origin_is_read_only()
    {
        var document = LoadContract();
        var paths = Assert.IsType<YamlMappingNode>(document[new YamlScalarNode("paths")]);
        var components = Assert.IsType<YamlMappingNode>(document[new YamlScalarNode("components")]);
        var schemas = Assert.IsType<YamlMappingNode>(components[new YamlScalarNode("schemas")]);
        var parameters = Assert.IsType<YamlMappingNode>(components[new YamlScalarNode("parameters")]);
        var seed = Mapping(Mapping(paths, "/api/v1/admin/demo-data/seed"), "post");

        Assert.Equal("seedDemoData", Scalar(seed, "operationId"));
        var securityNames = Sequence(seed, "security").Children
            .SelectMany(item => Assert.IsType<YamlMappingNode>(item).Children.Keys.Select(key => key.ToString()))
            .ToArray();
        Assert.Contains("cookieAuth", securityNames);
        Assert.DoesNotContain("bearerAuth", securityNames);
        var parameterReferences = Sequence(seed, "parameters").Children
            .Select(parameter => Scalar(Assert.IsType<YamlMappingNode>(parameter), "$ref"))
            .ToArray();
        Assert.Contains("#/components/parameters/CsrfHeader", parameterReferences);
        Assert.Contains("#/components/parameters/DemoDataIdempotencyKey", parameterReferences);
        var keySchema = Mapping(Mapping(parameters, "DemoDataIdempotencyKey"), "schema");
        Assert.Equal("16", Scalar(keySchema, "minLength"));
        Assert.Equal("128", Scalar(keySchema, "maxLength"));
        Assert.Equal("#/components/responses/DemoDataConflict", Scalar(Mapping(Mapping(seed, "responses"), "409"), "$ref"));

        var demoResponse = Mapping(Mapping(schemas, "DemoDataSeedResponse"), "properties");
        Assert.Equal("demo-v2", Sequence(Mapping(demoResponse, "version"), "enum").Children.Single().ToString());
        foreach (var count in new[] { "groupCount", "customerCount", "contactCount", "activityCount", "commitmentCount" })
        {
            Assert.Equal("integer", Scalar(Mapping(demoResponse, count), "type"));
            Assert.Equal("0", Scalar(Mapping(demoResponse, count), "minimum"));
        }
        var requiredDemoFields = Sequence(Mapping(schemas, "DemoDataSeedResponse"), "required")
            .Children.Select(value => value.ToString()).ToArray();
        Assert.Contains("groupCount", requiredDemoFields);
        Assert.Contains("contactCount", requiredDemoFields);
        Assert.Contains("commitmentCount", requiredDemoFields);

        foreach (var schemaName in new[] { "Customer", "CustomerListItem" })
        {
            var origin = Mapping(Mapping(Mapping(schemas, schemaName), "properties"), "creationOrigin");
            Assert.Equal("#/components/schemas/CreationOrigin", Scalar(origin, "$ref"));
            Assert.Equal("true", Scalar(origin, "readOnly"));
        }

        var customerRequestProperties = Mapping(Mapping(schemas, "CreateCustomerRequest"), "properties");
        Assert.DoesNotContain(customerRequestProperties.Children.Keys, key => key.ToString() == "creationOrigin");
        Assert.Equal(new[] { "STANDARD", "HUMAN_CONFIRMED_AI_PROPOSAL" },
            Sequence(Mapping(schemas, "CreationOrigin"), "enum").Children.Select(value => value.ToString()).ToArray());
    }

    [Fact]
    public void Geoapify_suggestions_and_primary_customer_map_extent_are_documented()
    {
        var document = LoadContract();
        var paths = Assert.IsType<YamlMappingNode>(document[new YamlScalarNode("paths")]);
        var components = Assert.IsType<YamlMappingNode>(document[new YamlScalarNode("components")]);
        var schemas = Assert.IsType<YamlMappingNode>(components[new YamlScalarNode("schemas")]);

        var suggestionsPath = Mapping(paths, "/api/v1/customers/address-suggestions");
        var suggestions = Mapping(suggestionsPath, "post");
        Assert.Equal("suggestCustomerAddresses", Scalar(suggestions, "operationId"));
        var requestSchema = Mapping(
            Mapping(Mapping(Mapping(suggestions, "requestBody"), "content"), "application/json"), "schema");
        Assert.Equal("#/components/schemas/AddressSuggestionRequest", Scalar(requestSchema, "$ref"));
        var requestProperties = Mapping(Mapping(schemas, "AddressSuggestionRequest"), "properties");
        Assert.Equal("3", Scalar(Mapping(requestProperties, "text"), "minLength"));
        Assert.Equal("200", Scalar(Mapping(requestProperties, "text"), "maxLength"));
        Assert.Equal("^[A-Z]{2}$", Scalar(Mapping(requestProperties, "countryCode"), "pattern"));
        Assert.Contains(Sequence(suggestions, "parameters").Children, parameter =>
            Scalar(Assert.IsType<YamlMappingNode>(parameter), "$ref") == "#/components/parameters/ConditionalCsrfHeader");
        var securitySchemes = Sequence(suggestions, "security").Children
            .Select(security => Assert.IsType<YamlMappingNode>(security))
            .SelectMany(security => security.Children.Keys.Select(key => key.ToString()))
            .ToArray();
        Assert.Contains("cookieAuth", securitySchemes);
        Assert.Contains("bearerAuth", securitySchemes);
        var suggestionResponses = Mapping(suggestions, "responses");
        AssertNoStoreHeader(suggestions, "200");
        Assert.Equal("#/components/responses/ServiceUnavailable", Scalar(Mapping(suggestionResponses, "503"), "$ref"));
        Assert.Equal("#/components/responses/BadGateway", Scalar(Mapping(suggestionResponses, "502"), "$ref"));

        var extentPath = Mapping(paths, "/api/v1/maps/customers/extent");
        var extent = Mapping(extentPath, "get");
        Assert.Equal("getMapCustomerExtent", Scalar(extent, "operationId"));
        var extentResponse = Mapping(Mapping(extent, "responses"), "200");
        var extentResponseSchema = Mapping(Mapping(Mapping(extentResponse, "content"), "application/json"), "schema");
        Assert.Equal("#/components/schemas/MapCustomerExtent", Scalar(extentResponseSchema, "$ref"));
        AssertNoStoreHeader(extent, "200");
        var customerMap = Mapping(paths, "/api/v1/maps/customers");
        Assert.Contains("primary", Scalar(Mapping(customerMap, "get"), "description") ?? string.Empty, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Mvp003_contract_defines_admin_otp_flow_without_invitation_tokens()
    {
        var document = LoadContract();
        var paths = Assert.IsType<YamlMappingNode>(document[new YamlScalarNode("paths")]);
        var schemas = Assert.IsType<YamlMappingNode>(
            Assert.IsType<YamlMappingNode>(document[new YamlScalarNode("components")])[new YamlScalarNode("schemas")]);

        foreach (var path in new[]
                 {
                     "/api/v1/admin/invitations",
                     "/api/v1/admin/invitations/{invitationId}/resend",
                     "/api/v1/admin/invitations/{invitationId}/revoke",
                     "/api/v1/admin/users",
                     "/api/v1/admin/users/{userId}",
                     "/api/v1/auth/invitations/otp/request",
                     "/api/v1/auth/invitations/accept"
                 })
        {
            Assert.Contains(paths.Children.Keys, candidate => candidate.ToString() == path);
        }

        var invitationRequest = Mapping(schemas, "InvitationRegistrationRequest");
        var invitationProperties = Mapping(invitationRequest, "properties");
        Assert.Equal("^[0-9]{6}$", Scalar(Mapping(invitationProperties, "code"), "pattern"));
        Assert.DoesNotContain("invitationToken", invitationProperties.Children.Keys.Select(key => key.ToString()), StringComparer.Ordinal);
        Assert.DoesNotContain("token", invitationProperties.Children.Keys.Select(key => key.ToString()), StringComparer.OrdinalIgnoreCase);

        var createInvitation = Mapping(paths, "/api/v1/admin/invitations");
        var createOperation = Mapping(createInvitation, "post");
        var createParameters = Sequence(createOperation, "parameters");
        Assert.Contains(createParameters.Children, parameter => Scalar(Assert.IsType<YamlMappingNode>(parameter), "$ref") == "#/components/parameters/IdempotencyKey");
        Assert.Contains(createParameters.Children, parameter => Scalar(Assert.IsType<YamlMappingNode>(parameter), "$ref") == "#/components/parameters/CsrfHeader");

        var otpRequest = Mapping(paths, "/api/v1/auth/invitations/otp/request");
        var otpRequestOperation = Mapping(otpRequest, "post");
        Assert.Equal("requestInvitationOtp", Scalar(otpRequestOperation, "operationId"));
        Assert.NotNull(Scalar(Mapping(Mapping(otpRequestOperation, "responses"), "202"), "description"));

        var acceptOperation = Mapping(Mapping(paths, "/api/v1/auth/invitations/accept"), "post");
        Assert.Equal("acceptInvitationWithOtp", Scalar(acceptOperation, "operationId"));
        var registrationSchema = Mapping(
            Mapping(Mapping(Mapping(acceptOperation, "requestBody"), "content"), "application/json"), "schema");
        Assert.Equal("#/components/schemas/InvitationRegistrationRequest", Scalar(registrationSchema, "$ref"));

        var invitationSummary = Mapping(schemas, "InvitationSummary");
        var summaryProperties = Mapping(invitationSummary, "properties");
        Assert.DoesNotContain("token", summaryProperties.Children.Keys.Select(key => key.ToString()), StringComparer.OrdinalIgnoreCase);
        Assert.Contains(summaryProperties.Children.Keys, key => key.ToString() == "lastInvitationEmailAttemptAtUtc");
        Assert.Contains(summaryProperties.Children.Keys, key => key.ToString() == "lastInvitationEmailDeliveryStatus");

        var resendOperation = Mapping(Mapping(paths, "/api/v1/admin/invitations/{invitationId}/resend"), "post");
        Assert.Equal("resendInvitationEmail", Scalar(resendOperation, "operationId"));
        var resendParameters = Sequence(resendOperation, "parameters");
        Assert.Contains(resendParameters.Children, parameter => Scalar(Assert.IsType<YamlMappingNode>(parameter), "$ref") == "#/components/parameters/CsrfHeader");
        Assert.Contains(resendParameters.Children, parameter => Scalar(Assert.IsType<YamlMappingNode>(parameter), "$ref") == "#/components/parameters/IdempotencyKey");
        var resendResponses = Mapping(resendOperation, "responses");
        var resendSchema = Mapping(Mapping(Mapping(Mapping(resendResponses, "200"), "content"), "application/json"), "schema");
        Assert.Equal("#/components/schemas/InvitationEmailDeliveryResult", Scalar(resendSchema, "$ref"));
    }

    [Fact]
    public void Mvp0031_contract_defines_password_recovery_and_change_without_confirmation_idempotency_key()
    {
        var document = LoadContract();
        var paths = Assert.IsType<YamlMappingNode>(document[new YamlScalarNode("paths")]);
        var components = Assert.IsType<YamlMappingNode>(document[new YamlScalarNode("components")]);
        var schemas = Assert.IsType<YamlMappingNode>(components[new YamlScalarNode("schemas")]);

        foreach (var path in new[]
                 {
                     "/api/v1/auth/password-recovery/request",
                     "/api/v1/auth/password-recovery/confirm",
                     "/api/v1/auth/password/change"
                 })
        {
            Assert.Contains(paths.Children.Keys, candidate => candidate.ToString() == path);
        }

        var requestOperation = Mapping(Mapping(paths, "/api/v1/auth/password-recovery/request"), "post");
        Assert.Equal("requestPasswordRecovery", Scalar(requestOperation, "operationId"));
        Assert.Contains(Sequence(requestOperation, "parameters").Children,
            parameter => Scalar(Assert.IsType<YamlMappingNode>(parameter), "$ref") == "#/components/parameters/CsrfHeader");
        Assert.NotNull(Mapping(Mapping(requestOperation, "responses"), "202"));
        Assert.Equal(
            "#/components/schemas/PasswordRecoveryRequest",
            Scalar(Mapping(Mapping(Mapping(Mapping(requestOperation, "requestBody"), "content"), "application/json"), "schema"), "$ref"));

        var confirmOperation = Mapping(Mapping(paths, "/api/v1/auth/password-recovery/confirm"), "post");
        Assert.Equal("confirmPasswordRecovery", Scalar(confirmOperation, "operationId"));
        var confirmParameters = Sequence(confirmOperation, "parameters");
        Assert.Contains(confirmParameters.Children,
            parameter => Scalar(Assert.IsType<YamlMappingNode>(parameter), "$ref") == "#/components/parameters/CsrfHeader");
        Assert.DoesNotContain(confirmParameters.Children,
            parameter => Scalar(Assert.IsType<YamlMappingNode>(parameter), "$ref") == "#/components/parameters/IdempotencyKey");
        Assert.NotNull(Mapping(Mapping(confirmOperation, "responses"), "204"));
        Assert.Equal(
            "#/components/schemas/PasswordRecoveryConfirmationRequest",
            Scalar(Mapping(Mapping(Mapping(Mapping(confirmOperation, "requestBody"), "content"), "application/json"), "schema"), "$ref"));

        var changeOperation = Mapping(Mapping(paths, "/api/v1/auth/password/change"), "post");
        Assert.Equal("changePassword", Scalar(changeOperation, "operationId"));
        var changeSecurity = Sequence(changeOperation, "security");
        Assert.Contains(changeSecurity.Children,
            requirement => Assert.IsType<YamlMappingNode>(requirement).Children.Keys.Any(key => key.ToString() == "cookieAuth"));
        Assert.NotNull(Mapping(Mapping(changeOperation, "responses"), "204"));
        Assert.Equal(
            "#/components/schemas/ChangePasswordRequest",
            Scalar(Mapping(Mapping(Mapping(Mapping(changeOperation, "requestBody"), "content"), "application/json"), "schema"), "$ref"));

        var recoveryConfirmation = Mapping(schemas, "PasswordRecoveryConfirmationRequest");
        var recoveryProperties = Mapping(recoveryConfirmation, "properties");
        Assert.Equal("^[0-9]{6}$", Scalar(Mapping(recoveryProperties, "code"), "pattern"));
        var requested = Mapping(schemas, "PasswordRecoveryRequested");
        Assert.Equal(
            "If the address is eligible, recovery instructions have been sent.",
            Scalar(Mapping(Mapping(requested, "properties"), "message"), "const"));
    }

    [Fact]
    public void New_password_policy_is_shared_by_bootstrap_registration_recovery_and_change()
    {
        var schemas = Mapping(Mapping(LoadContract(), "components"), "schemas");
        var policy = Mapping(schemas, "NewPassword");
        Assert.Equal("12", Scalar(policy, "minLength"));
        Assert.Equal("128", Scalar(policy, "maxLength"));
        var pattern = Assert.IsType<string>(Scalar(policy, "pattern"));
        Assert.Matches(pattern, "Password12!a");
        Assert.DoesNotMatch(pattern, "password123!");
        Assert.DoesNotMatch(pattern, "PASSWORD123!");
        Assert.DoesNotMatch(pattern, "Passwordword!");
        Assert.DoesNotMatch(pattern, "Password1234");
        foreach (var (schema, property) in new[]
                 {
                     ("BootstrapRequest", "password"),
                     ("InvitationRegistrationRequest", "password"),
                     ("PasswordRecoveryConfirmationRequest", "newPassword"),
                     ("ChangePasswordRequest", "newPassword")
                 })
        {
            Assert.Equal("#/components/schemas/NewPassword",
                Scalar(Mapping(Mapping(Mapping(schemas, schema), "properties"), property), "$ref"));
        }
    }

    [Fact]
    public void Mvp004_contract_exposes_only_the_approved_identity_surface()
    {
        var document = LoadContract();
        var paths = Assert.IsType<YamlMappingNode>(document[new YamlScalarNode("paths")]);
        var components = Assert.IsType<YamlMappingNode>(document[new YamlScalarNode("components")]);
        var securitySchemes = Mapping(components, "securitySchemes");

        foreach (var path in new[]
                 {
                     "/api/v1/admin/integrations",
                     "/api/v1/admin/integrations/{integrationId}/credentials",
                     "/api/v1/admin/integrations/{integrationId}/credentials/{credentialId}/revoke",
                     "/api/v1/admin/integrations/{integrationId}/deactivate",
                     "/api/v1/integrations/self"
                 })
        {
            Assert.Contains(paths.Children.Keys, candidate => candidate.ToString() == path);
        }

        Assert.Contains(securitySchemes.Children.Keys, key => key.ToString() == "bearerAuth");
        Assert.DoesNotContain(paths.Children.Keys, candidate => candidate.ToString().Contains("rotate", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(paths.Children.Keys, candidate => candidate.ToString().Contains("reactivate", StringComparison.OrdinalIgnoreCase));

        var selfOperation = Mapping(Mapping(paths, "/api/v1/integrations/self"), "get");
        var selfSecurity = Sequence(selfOperation, "security");
        Assert.Contains(selfSecurity.Children, requirement => Assert.IsType<YamlMappingNode>(requirement).Children.Keys.Any(key => key.ToString() == "bearerAuth"));

        var createOperation = Mapping(Mapping(paths, "/api/v1/admin/integrations"), "post");
        var createSecurity = Sequence(createOperation, "security");
        Assert.Contains(createSecurity.Children, requirement => Assert.IsType<YamlMappingNode>(requirement).Children.Keys.Any(key => key.ToString() == "cookieAuth"));
        Assert.DoesNotContain(createSecurity.Children, requirement => Assert.IsType<YamlMappingNode>(requirement).Children.Keys.Any(key => key.ToString() == "bearerAuth"));

        foreach (var operation in new[]
                 {
                     Mapping(Mapping(paths, "/api/v1/admin/integrations"), "get"),
                     Mapping(Mapping(paths, "/api/v1/admin/integrations/{integrationId}/credentials"), "get")
                 })
        {
            var responses = Mapping(operation, "responses");
            Assert.Equal(
                "#/components/responses/RateLimited",
                Scalar(Assert.IsType<YamlMappingNode>(responses[new YamlScalarNode("429")]), "$ref"));
        }

        var rateLimited = Mapping(Mapping(components, "responses"), "RateLimited");
        var retryAfter = Mapping(Mapping(rateLimited, "headers"), "Retry-After");
        Assert.Equal("integer", Scalar(Mapping(retryAfter, "schema"), "type"));
    }

    [Fact]
    public void Mvp0051_customer_foundation_contract_exposes_only_slice_one_operations()
    {
        var document = LoadContract();
        var paths = Assert.IsType<YamlMappingNode>(document[new YamlScalarNode("paths")]);
        var components = Assert.IsType<YamlMappingNode>(document[new YamlScalarNode("components")]);
        var schemas = Assert.IsType<YamlMappingNode>(components[new YamlScalarNode("schemas")]);
        foreach (var path in new[] { "/api/v1/customers", "/api/v1/customers/{customerId}", "/api/v1/reference/countries" })
            Assert.Contains(paths.Children.Keys, candidate => candidate.ToString() == path);
        Assert.Equal("createCustomer", Scalar(Mapping(Mapping(paths, "/api/v1/customers"), "post"), "operationId"));
        Assert.Equal("getCustomer", Scalar(Mapping(Mapping(paths, "/api/v1/customers/{customerId}"), "get"), "operationId"));
        Assert.Equal("listReferenceCountries", Scalar(Mapping(Mapping(paths, "/api/v1/reference/countries"), "get"), "operationId"));
        var createResponses = Mapping(Mapping(paths, "/api/v1/customers"), "post");
        Assert.Equal("#/components/responses/PayloadTooLarge", Scalar(Assert.IsType<YamlMappingNode>(Mapping(createResponses, "responses")[new YamlScalarNode("413")]), "$ref"));
        var permissions = Mapping(schemas, "IntegrationPermission");
        var enumValues = Sequence(permissions, "enum").Children.Select(node => node.ToString()).ToArray();
        Assert.Contains("customers.read", enumValues);
        Assert.Contains("customers.write", enumValues);

        var addressProperties = Mapping(Mapping(schemas, "CreateCustomerAddressRequest"), "properties");
        var addressRequired = Sequence(Mapping(schemas, "CreateCustomerAddressRequest"), "required").Children.Select(node => node.ToString()).ToArray();
        Assert.Contains("label", addressRequired);
        Assert.Contains("addressLine1", addressRequired);
        Assert.Equal("string", Scalar(Mapping(addressProperties, "label"), "type"));
        Assert.Equal("80", Scalar(Mapping(addressProperties, "label"), "maxLength"));
        Assert.Equal("200", Scalar(Mapping(addressProperties, "addressLine1"), "maxLength"));
        Assert.Contains("City", Scalar(Mapping(addressProperties, "locality"), "description"), StringComparison.OrdinalIgnoreCase);
        var primaryProperty = Mapping(addressProperties, "isPrimary");
        Assert.Null(Scalar(primaryProperty, "default"));
        Assert.Contains("first address defaults to primary", Scalar(primaryProperty, "description"), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Mvp0051_slice_two_contract_defines_search_patch_and_address_mutations()
    {
        var document = LoadContract();
        var paths = Assert.IsType<YamlMappingNode>(document[new YamlScalarNode("paths")]);
        foreach (var path in new[]
                 {
                     "/api/v1/customers/duplicate-check",
                     "/api/v1/customers/{customerId}/addresses",
                     "/api/v1/customers/{customerId}/addresses/{addressId}"
                 })
            Assert.Contains(paths.Children.Keys, candidate => candidate.ToString() == path);
        Assert.Equal("listCustomers", Scalar(Mapping(Mapping(paths, "/api/v1/customers"), "get"), "operationId"));
        Assert.Equal("checkCustomerDuplicates", Scalar(Mapping(Mapping(paths, "/api/v1/customers/duplicate-check"), "get"), "operationId"));
        Assert.Equal("updateCustomer", Scalar(Mapping(Mapping(paths, "/api/v1/customers/{customerId}"), "patch"), "operationId"));
        var patchResponses = Mapping(Mapping(paths, "/api/v1/customers/{customerId}"), "patch");
        Assert.Equal("#/components/responses/PreconditionFailed", Scalar(Assert.IsType<YamlMappingNode>(Mapping(patchResponses, "responses")[new YamlScalarNode("412")]), "$ref"));
        var addressPatch = Mapping(Mapping(Mapping(paths, "/api/v1/customers/{customerId}/addresses/{addressId}"), "patch"), "requestBody");
        var addressPatchContent = Mapping(addressPatch, "content");
        var addressPatchSchema = Mapping(addressPatchContent, "application/merge-patch+json");
        Assert.Equal("#/components/schemas/CustomerAddressMergePatch", Scalar(Mapping(addressPatchSchema, "schema"), "$ref"));
        var customerSchema = Mapping(Assert.IsType<YamlMappingNode>(document[new YamlScalarNode("components")]), "schemas");
        var customerProperties = Mapping(Mapping(customerSchema, "Customer"), "properties");
        foreach (var property in new[] { "createdByUserDisplayName", "createdByIntegrationName", "updatedByUserDisplayName", "updatedByIntegrationName" })
            Assert.Contains(customerProperties.Children.Keys, candidate => candidate.ToString() == property);
    }

    [Fact]
    public void Mvp0052_slice_two_contract_defines_customer_group_assignment_and_filters()
    {
        var document = LoadContract();
        var paths = Assert.IsType<YamlMappingNode>(document[new YamlScalarNode("paths")]);
        var components = Assert.IsType<YamlMappingNode>(document[new YamlScalarNode("components")]);
        var schemas = Mapping(components, "schemas");
        var customers = Mapping(paths, "/api/v1/customers");
        var listParameters = Sequence(Mapping(customers, "get"), "parameters");
        Assert.Contains(listParameters.Children, parameter => Scalar(Assert.IsType<YamlMappingNode>(parameter), "$ref") == "#/components/parameters/CommercialGroupIdFilter");
        Assert.Contains(listParameters.Children, parameter => Scalar(Assert.IsType<YamlMappingNode>(parameter), "$ref") == "#/components/parameters/CustomerWithoutGroup");

        var customerProperties = Mapping(Mapping(schemas, "Customer"), "properties");
        var groupProperty = Mapping(customerProperties, "commercialGroupId");
        Assert.Equal("uuid", Scalar(groupProperty, "format"));
        var groupTypes = Assert.IsType<YamlSequenceNode>(groupProperty[new YamlScalarNode("type")]).Children.Select(node => node.ToString()).ToArray();
        Assert.Equal(new[] { "string", "null" }, groupTypes);
        var patchProperties = Mapping(Mapping(schemas, "CustomerMergePatch"), "properties");
        Assert.Contains("Omitted preserves", Scalar(Mapping(patchProperties, "commercialGroupId"), "description"), StringComparison.OrdinalIgnoreCase);
        var createProperties = Mapping(Mapping(schemas, "CreateCustomerRequest"), "properties");
        Assert.Equal("uuid", Scalar(Mapping(createProperties, "commercialGroupId"), "format"));
    }

    [Fact]
    public void Mvp0051_slice_three_contract_defines_admin_only_customer_deletion()
    {
        var document = LoadContract();
        var paths = Assert.IsType<YamlMappingNode>(document[new YamlScalarNode("paths")]);
        var delete = Mapping(Mapping(paths, "/api/v1/customers/{customerId}"), "delete");

        Assert.Equal("deleteCustomer", Scalar(delete, "operationId"));
        var security = Sequence(delete, "security");
        Assert.Single(security.Children);
        Assert.Contains(Assert.IsType<YamlMappingNode>(security.Children.Single()).Children.Keys,
            key => key.ToString() == "cookieAuth");

        var parameters = Sequence(delete, "parameters");
        foreach (var reference in new[] { "CustomerId", "ConditionalCsrfHeader", "IfMatch" })
            Assert.Contains(parameters.Children,
                parameter => Scalar(Assert.IsType<YamlMappingNode>(parameter), "$ref") == $"#/components/parameters/{reference}");

        var responses = Mapping(delete, "responses");
        foreach (var status in new[] { "204", "401", "403", "404", "409", "412", "428", "429" })
            Assert.Contains(responses.Children.Keys, key => key.ToString() == status);
    }

    [Fact]
    public void Mvp0052_slice_one_contract_defines_group_lifecycle_and_independent_permissions()
    {
        var document = LoadContract();
        var paths = Assert.IsType<YamlMappingNode>(document[new YamlScalarNode("paths")]);
        var components = Assert.IsType<YamlMappingNode>(document[new YamlScalarNode("components")]);
        var schemas = Mapping(components, "schemas");

        foreach (var path in new[] { "/api/v1/commercial-groups", "/api/v1/commercial-groups/{groupId}" })
            Assert.Contains(paths.Children.Keys, candidate => candidate.ToString() == path);

        var collection = Mapping(paths, "/api/v1/commercial-groups");
        Assert.Equal("listCommercialGroups", Scalar(Mapping(collection, "get"), "operationId"));
        Assert.Equal("createCommercialGroup", Scalar(Mapping(collection, "post"), "operationId"));
        var detail = Mapping(paths, "/api/v1/commercial-groups/{groupId}");
        Assert.Equal("getCommercialGroup", Scalar(Mapping(detail, "get"), "operationId"));
        Assert.Equal("updateCommercialGroup", Scalar(Mapping(detail, "patch"), "operationId"));
        Assert.Equal("deleteCommercialGroup", Scalar(Mapping(detail, "delete"), "operationId"));

        var createParameters = Sequence(Mapping(collection, "post"), "parameters");
        Assert.Contains(createParameters.Children, parameter => Scalar(Assert.IsType<YamlMappingNode>(parameter), "$ref") == "#/components/parameters/CommercialGroupIdempotencyKey");
        var createSecurity = Sequence(Mapping(collection, "post"), "security");
        Assert.Contains(createSecurity.Children, requirement => Assert.IsType<YamlMappingNode>(requirement).Children.Keys.Any(key => key.ToString() == "cookieAuth"));
        Assert.Contains(createSecurity.Children, requirement => Assert.IsType<YamlMappingNode>(requirement).Children.Keys.Any(key => key.ToString() == "bearerAuth"));

        var groupSchema = Mapping(schemas, "CommercialGroup");
        var groupProperties = Mapping(groupSchema, "properties");
        Assert.Equal("100", Scalar(Mapping(groupProperties, "name"), "maxLength"));
        Assert.Equal("500", Scalar(Mapping(groupProperties, "description"), "maxLength"));
        var deleteResponses = Mapping(Mapping(detail, "delete"), "responses");
        Assert.Equal("#/components/responses/CommercialGroupConflict", Scalar(Assert.IsType<YamlMappingNode>(deleteResponses[new YamlScalarNode("409")]), "$ref"));
    }

    [Fact]
    public void Mvp006_contract_defines_nested_contacts_without_name_uniqueness()
    {
        var document = LoadContract();
        var paths = Assert.IsType<YamlMappingNode>(document[new YamlScalarNode("paths")]);
        var components = Assert.IsType<YamlMappingNode>(document[new YamlScalarNode("components")]);
        var schemas = Mapping(components, "schemas");
        foreach (var path in new[] { "/api/v1/customers/{customerId}/contacts", "/api/v1/customers/{customerId}/contacts/{contactId}" })
            Assert.Contains(paths.Children.Keys, candidate => candidate.ToString() == path);

        var collection = Mapping(paths, "/api/v1/customers/{customerId}/contacts");
        Assert.Equal("listCustomerContacts", Scalar(Mapping(collection, "get"), "operationId"));
        Assert.Equal("createCustomerContact", Scalar(Mapping(collection, "post"), "operationId"));
        var detail = Mapping(paths, "/api/v1/customers/{customerId}/contacts/{contactId}");
        Assert.Equal("getCustomerContact", Scalar(Mapping(detail, "get"), "operationId"));
        Assert.Equal("updateCustomerContact", Scalar(Mapping(detail, "patch"), "operationId"));
        Assert.Equal("deleteCustomerContact", Scalar(Mapping(detail, "delete"), "operationId"));

        var contactProperties = Mapping(Mapping(schemas, "Contact"), "properties");
        Assert.Equal("150", Scalar(Mapping(contactProperties, "name"), "maxLength"));
        Assert.Equal("100", Scalar(Mapping(contactProperties, "role"), "maxLength"));
        Assert.Equal("254", Scalar(Mapping(contactProperties, "email"), "maxLength"));
        Assert.Equal("40", Scalar(Mapping(contactProperties, "phone"), "maxLength"));
        var required = Sequence(Mapping(schemas, "CreateContactRequest"), "required").Children.Select(node => node.ToString()).ToArray();
        Assert.Contains("name", required);
        Assert.DoesNotContain("unique", contactProperties.Children.Keys.Select(key => key.ToString()), StringComparer.OrdinalIgnoreCase);
        var permissions = Sequence(Mapping(schemas, "IntegrationPermission"), "enum").Children.Select(node => node.ToString()).ToArray();
        Assert.Contains("contacts.read", permissions);
        Assert.Contains("contacts.write", permissions);
    }

    [Fact]
    public void Mvp009_contract_defines_owner_private_notes_and_independent_permissions()
    {
        var document = LoadContract();
        var paths = Assert.IsType<YamlMappingNode>(document[new YamlScalarNode("paths")]);
        var components = Assert.IsType<YamlMappingNode>(document[new YamlScalarNode("components")]);
        var schemas = Mapping(components, "schemas");
        foreach (var path in new[] { "/api/v1/private-notes", "/api/v1/private-notes/{noteId}", "/api/v1/private-notes/{noteId}/audio" })
            Assert.Contains(paths.Children.Keys, candidate => candidate.ToString() == path);

        var collection = Mapping(paths, "/api/v1/private-notes");
        Assert.Equal("listPrivateNotes", Scalar(Mapping(collection, "get"), "operationId"));
        Assert.Equal("createPrivateNote", Scalar(Mapping(collection, "post"), "operationId"));
        var detail = Mapping(paths, "/api/v1/private-notes/{noteId}");
        Assert.Equal("getPrivateNote", Scalar(Mapping(detail, "get"), "operationId"));
        Assert.Equal("updatePrivateNote", Scalar(Mapping(detail, "patch"), "operationId"));
        Assert.Equal("deletePrivateNote", Scalar(Mapping(detail, "delete"), "operationId"));

        var audio = Mapping(paths, "/api/v1/private-notes/{noteId}/audio");
        Assert.Equal("uploadPrivateNoteAudio", Scalar(Mapping(audio, "post"), "operationId"));
        Assert.Equal("downloadPrivateNoteAudio", Scalar(Mapping(audio, "get"), "operationId"));
        Assert.Equal("deletePrivateNoteAudio", Scalar(Mapping(audio, "delete"), "operationId"));
        var downloadParameters = Sequence(Mapping(audio, "get"), "parameters");
        Assert.Contains(downloadParameters.Children, parameter => Scalar(Assert.IsType<YamlMappingNode>(parameter), "$ref") == "#/components/parameters/PrivateNoteAudioFormat");
        foreach (var reference in new[] { "PrivateNoteId", "ConditionalCsrfHeader", "PrivateNoteIfMatch", "PrivateNoteAudioIdempotencyKey" })
            Assert.Contains(Sequence(Mapping(audio, "post"), "parameters").Children,
                parameter => Scalar(Assert.IsType<YamlMappingNode>(parameter), "$ref") == $"#/components/parameters/{reference}");
        foreach (var reference in new[] { "PrivateNoteId", "ConditionalCsrfHeader", "PrivateNoteIfMatch" })
            Assert.Contains(Sequence(Mapping(audio, "delete"), "parameters").Children,
                parameter => Scalar(Assert.IsType<YamlMappingNode>(parameter), "$ref") == $"#/components/parameters/{reference}");
        var downloadContent = Mapping(Mapping(Mapping(Mapping(audio, "get"), "responses"), "200"), "content");
        foreach (var mediaType in new[] { "audio/mpeg", "audio/wav", "audio/mp4", "audio/webm" })
            Assert.Contains(downloadContent.Children.Keys, key => key.ToString() == mediaType);
        Assert.DoesNotContain(downloadContent.Children.Keys, key => key.ToString() == "audio/*");
        Assert.Contains(Mapping(audio, "get").Children.Keys, key => key.ToString() == "responses");
        Assert.Equal("original", Scalar(Mapping(Mapping(Mapping(components, "parameters"), "PrivateNoteAudioFormat"), "schema"), "default"));
        Assert.Equal(["original", "mp3"], Sequence(Mapping(Mapping(Mapping(components, "parameters"), "PrivateNoteAudioFormat"), "schema"), "enum").Children.Select(node => node.ToString()).ToArray());

        var noteProperties = Mapping(Mapping(schemas, "PrivateNote"), "properties");
        Assert.Equal("uuid", Scalar(Mapping(noteProperties, "id"), "format"));
        Assert.Equal("20000", Scalar(Mapping(noteProperties, "text"), "maxLength"));
        var audioProperties = Mapping(Mapping(schemas, "PrivateNoteAudio"), "properties");
        Assert.Equal("26214400", Scalar(Mapping(audioProperties, "byteLength"), "maximum"));
        Assert.Equal("600", Scalar(Mapping(audioProperties, "durationSeconds"), "maximum"));
        Assert.Equal(["audio"], Sequence(Mapping(schemas, "PrivateNoteAudioUploadRequest"), "required").Children.Select(node => node.ToString()));
        var createProperties = Mapping(Mapping(schemas, "PrivateNoteCreateRequest"), "properties");
        Assert.Equal("20000", Scalar(Mapping(createProperties, "text"), "maxLength"));
        Assert.Contains("customerId", createProperties.Children.Keys.Select(key => key.ToString()));
        Assert.Equal("array", Scalar(Mapping(createProperties, "audio"), "type"));
        Assert.Equal("12", Scalar(Mapping(createProperties, "audio"), "maxItems"));
        Assert.Equal("binary", Scalar(Mapping(Mapping(createProperties, "audio"), "items"), "format"));
        Assert.Equal("26214400", Scalar(Mapping(Mapping(createProperties, "audio"), "items"), "maxLength"));
        var clipAudio = Mapping(paths, "/api/v1/private-notes/{noteId}/audio-clips/{clipId}/audio");
        Assert.Equal("downloadPrivateNoteAudioClip", Scalar(Mapping(clipAudio, "get"), "operationId"));
        Assert.Contains(Sequence(Mapping(clipAudio, "get"), "parameters").Children,
            parameter => Scalar(Assert.IsType<YamlMappingNode>(parameter), "$ref") == "#/components/parameters/PrivateNoteAudioClipId");
        var clipProperties = Mapping(Mapping(schemas, "PrivateNoteAudioClip"), "properties");
        Assert.Equal("255", Scalar(Mapping(clipProperties, "originalFileName"), "maxLength"));
        Assert.Equal("12", Scalar(Mapping(noteProperties, "audioClips"), "maxItems"));
        var patchProperties = Mapping(Mapping(schemas, "PrivateNoteMergePatch"), "properties");
        Assert.Contains("customerId", patchProperties.Children.Keys.Select(key => key.ToString()));
        Assert.Equal("uuid", Scalar(Mapping(patchProperties, "customerId"), "format"));
        Assert.Contains("string", SequenceType(Mapping(patchProperties, "customerId")));
        Assert.Contains("null", SequenceType(Mapping(patchProperties, "customerId")));
        Assert.Equal("boolean", Scalar(Mapping(patchProperties, "removeAudio"), "type"));
        Assert.Equal("false", Scalar(Mapping(patchProperties, "removeAudio"), "default"));
        Assert.DoesNotContain("required", Mapping(schemas, "PrivateNoteMergePatch").Children.Keys.Select(key => key.ToString()));
        var permissions = Sequence(Mapping(schemas, "IntegrationPermission"), "enum").Children.Select(node => node.ToString()).ToArray();
        Assert.Contains("private-notes.read", permissions);
        Assert.Contains("private-notes.write", permissions);
    }

    [Fact]
    public void Mvp007_slice_two_contract_defines_nested_activity_mutations_and_independent_permissions()
    {
        var document = LoadContract();
        var paths = Assert.IsType<YamlMappingNode>(document[new YamlScalarNode("paths")]);
        var components = Assert.IsType<YamlMappingNode>(document[new YamlScalarNode("components")]);
        var schemas = Mapping(components, "schemas");
        var collection = Mapping(paths, "/api/v1/customers/{customerId}/activities");
        var detail = Mapping(paths, "/api/v1/customers/{customerId}/activities/{activityId}");
        Assert.Equal("createCustomerActivity", Scalar(Mapping(collection, "post"), "operationId"));
        Assert.Equal("getCustomerActivity", Scalar(Mapping(detail, "get"), "operationId"));
        Assert.Equal("updateCustomerActivity", Scalar(Mapping(detail, "patch"), "operationId"));
        Assert.Equal("deleteCustomerActivity", Scalar(Mapping(detail, "delete"), "operationId"));

        var createParameters = Sequence(Mapping(collection, "post"), "parameters");
        Assert.Contains(createParameters.Children, parameter => Scalar(Assert.IsType<YamlMappingNode>(parameter), "$ref") == "#/components/parameters/ActivityIdempotencyKey");
        var patchParameters = Sequence(Mapping(detail, "patch"), "parameters");
        Assert.Contains(patchParameters.Children, parameter => Scalar(Assert.IsType<YamlMappingNode>(parameter), "$ref") == "#/components/parameters/ActivityIfMatch");
        var deleteParameters = Sequence(Mapping(detail, "delete"), "parameters");
        Assert.Contains(deleteParameters.Children, parameter => Scalar(Assert.IsType<YamlMappingNode>(parameter), "$ref") == "#/components/parameters/ActivityIfMatch");

        var activityProperties = Mapping(Mapping(schemas, "Activity"), "properties");
        Assert.Equal("200", Scalar(Mapping(activityProperties, "title"), "maxLength"));
        Assert.Contains("title", Sequence(Mapping(schemas, "CreateActivityRequest"), "required").Children.Select(node => node.ToString()));
        Assert.Contains("responsibleUserDisplayName", activityProperties.Children.Keys.Select(key => key.ToString()));
        Assert.Equal("20000", Scalar(Mapping(activityProperties, "notes"), "maxLength"));
        Assert.Equal("2000", Scalar(Mapping(activityProperties, "summary"), "maxLength"));
        Assert.Equal("500", Scalar(Mapping(activityProperties, "location"), "maxLength"));
        var permissions = Sequence(Mapping(schemas, "IntegrationPermission"), "enum").Children.Select(node => node.ToString()).ToArray();
        Assert.Contains("activities.read", permissions);
        Assert.Contains("activities.write", permissions);
        var activityTypes = Sequence(Mapping(schemas, "ActivityType"), "enum").Children.Select(node => node.ToString()).ToArray();
        Assert.Equal(["VISIT", "CALL", "EMAIL", "MEETING", "MESSAGE"], activityTypes);
        Assert.Equal("#/components/responses/ActivityConflict", Scalar(Assert.IsType<YamlMappingNode>(Mapping(Mapping(detail, "delete"), "responses")[new YamlScalarNode("409")]), "$ref"));
    }

    [Fact]
    public void Mvp007_slice_three_contract_defines_global_and_customer_timeline_queries()
    {
        var document = LoadContract();
        var paths = Assert.IsType<YamlMappingNode>(document[new YamlScalarNode("paths")]);
        var components = Assert.IsType<YamlMappingNode>(document[new YamlScalarNode("components")]);
        var schemas = Mapping(components, "schemas");

        var global = Mapping(paths, "/api/v1/activities");
        var customer = Mapping(paths, "/api/v1/customers/{customerId}/activities");
        Assert.Equal("listActivities", Scalar(Mapping(global, "get"), "operationId"));
        Assert.Equal("listCustomerActivities", Scalar(Mapping(customer, "get"), "operationId"));

        var globalParameters = Sequence(Mapping(global, "get"), "parameters").Children
            .Select(node => Scalar(Assert.IsType<YamlMappingNode>(node), "$ref"))
            .ToArray();
        Assert.Contains("#/components/parameters/ActivityCustomerIdFilter", globalParameters);
        Assert.Contains("#/components/parameters/ActivityCommercialGroupIdFilter", globalParameters);
        Assert.Contains("#/components/parameters/ActivityCursor", globalParameters);
        Assert.Contains("#/components/parameters/ActivityTimelineReference", globalParameters);
        Assert.Contains("#/components/parameters/ActivityLimit", globalParameters);
        Assert.Contains("#/components/parameters/ActivityQuery", globalParameters);
        var customerParameters = Sequence(Mapping(customer, "get"), "parameters").Children
            .Select(node => Scalar(Assert.IsType<YamlMappingNode>(node), "$ref"))
            .ToArray();
        Assert.Contains("#/components/parameters/CustomerId", customerParameters);
        Assert.Contains("#/components/parameters/ActivityTimelineReference", customerParameters);
        Assert.DoesNotContain("#/components/parameters/ActivityCustomerIdFilter", customerParameters);
        Assert.Contains("#/components/parameters/ActivityQuery", customerParameters);
        var activityQuery = Mapping(Mapping(components, "parameters"), "ActivityQuery");
        Assert.Equal("100", Scalar(Mapping(activityQuery, "schema"), "maxLength"));

        var timeline = Mapping(schemas, "ActivityTimelineResponse");
        var required = Sequence(timeline, "required").Children.Select(node => node.ToString()).ToArray();
        Assert.Equal(["items", "nextCursor", "timelineReference", "hasMore", "asOfUtc", "section"], required);
        var timelineProperties = Mapping(timeline, "properties");
        Assert.Equal("2048", Scalar(Mapping(timelineProperties, "nextCursor"), "maxLength"));
        Assert.Equal("2048", Scalar(Mapping(timelineProperties, "timelineReference"), "maxLength"));
        Assert.Equal("#/components/schemas/ActivitySection", Scalar(Mapping(timelineProperties, "section"), "$ref"));
        var responses = Mapping(components, "responses");
        Assert.NotNull(responses[new YamlScalarNode("ActivityCursorReferenceConflict")]);
        Assert.Equal("#/components/responses/ActivityCursorReferenceConflict",
            Scalar(Mapping(Mapping(Mapping(customer, "get"), "responses"), "400"), "$ref"));
    }

    [Fact]
    public void Mvp007_slice_four_contract_defines_active_responsible_user_catalogue()
    {
        var document = LoadContract();
        var paths = Assert.IsType<YamlMappingNode>(document[new YamlScalarNode("paths")]);
        var components = Assert.IsType<YamlMappingNode>(document[new YamlScalarNode("components")]);
        var schemas = Mapping(components, "schemas");
        var operation = Mapping(Mapping(paths, "/api/v1/users/active"), "get");

        Assert.Equal("listActiveUsers", Scalar(operation, "operationId"));
        var security = Sequence(operation, "security");
        Assert.Contains(security.Children, requirement =>
            Assert.IsType<YamlMappingNode>(requirement).Children.Keys.Any(key => key.ToString() == "cookieAuth"));
        Assert.Contains(security.Children, requirement =>
            Assert.IsType<YamlMappingNode>(requirement).Children.Keys.Any(key => key.ToString() == "bearerAuth"));
        Assert.Contains(Sequence(operation, "parameters").Children,
            parameter => Scalar(Assert.IsType<YamlMappingNode>(parameter), "$ref") == "#/components/parameters/ActiveUserQuery");

        var activeUser = Mapping(schemas, "ActiveUserResponse");
        var activeUserProperties = Mapping(activeUser, "properties");
        Assert.Contains("displayName", activeUserProperties.Children.Keys.Select(key => key.ToString()));
        Assert.Contains("email", activeUserProperties.Children.Keys.Select(key => key.ToString()));
        var listSchema = Mapping(schemas, "ActiveUserListResponse");
        Assert.Equal("#/components/schemas/ActiveUserResponse",
            Scalar(Mapping(Mapping(Mapping(listSchema, "properties"), "items"), "items"), "$ref"));
    }

    [Fact]
    public void Mvp0071_slice_one_contract_defines_non_persisted_summary_generation()
    {
        var document = LoadContract();
        var paths = Assert.IsType<YamlMappingNode>(document[new YamlScalarNode("paths")]);
        var components = Assert.IsType<YamlMappingNode>(document[new YamlScalarNode("components")]);
        var schemas = Mapping(components, "schemas");
        var operation = Mapping(Mapping(paths, "/api/v1/ai/activity-summary"), "post");

        Assert.Equal("generateActivitySummary", Scalar(operation, "operationId"));
        var security = Sequence(operation, "security");
        Assert.Contains(security.Children, requirement =>
            Assert.IsType<YamlMappingNode>(requirement).Children.Keys.Any(key => key.ToString() == "cookieAuth"));
        Assert.Contains(security.Children, requirement =>
            Assert.IsType<YamlMappingNode>(requirement).Children.Keys.Any(key => key.ToString() == "bearerAuth"));

        var parameters = Sequence(operation, "parameters");
        Assert.Contains(parameters.Children,
            parameter => Scalar(Assert.IsType<YamlMappingNode>(parameter), "$ref") == "#/components/parameters/ConditionalCsrfHeader");
        Assert.DoesNotContain(parameters.Children,
            parameter => Scalar(Assert.IsType<YamlMappingNode>(parameter), "$ref") == "#/components/parameters/ActivityIdempotencyKey");

        var requestSchema = Mapping(schemas, "GenerateActivitySummaryRequest");
        Assert.Equal(["notes"], Sequence(requestSchema, "required").Children.Select(node => node.ToString()));
        var requestProperties = Mapping(requestSchema, "properties");
        Assert.Equal("20000", Scalar(Mapping(requestProperties, "notes"), "maxLength"));
        var activityTypeSchema = Mapping(requestProperties, "activityType");
        Assert.Equal("#/components/schemas/ActivityType",
            Scalar(Assert.IsType<YamlMappingNode>(Sequence(activityTypeSchema, "allOf").Children.Single()), "$ref"));
        Assert.DoesNotContain(requestProperties.Children.Keys,
            key => key.ToString() is "activityId" or "customerId" or "contactIds" or "responsibleUserId" or "etag");

        var lengthSchema = Mapping(requestProperties, "length");
        Assert.Equal("#/components/schemas/ActivitySummaryLength",
            Scalar(Assert.IsType<YamlMappingNode>(Sequence(lengthSchema, "allOf").Children.Single()), "$ref"));
        Assert.Equal("MEDIUM", Scalar(lengthSchema, "default"));
        Assert.Equal(["SHORT", "MEDIUM", "LONG"],
            Sequence(Mapping(schemas, "ActivitySummaryLength"), "enum").Children.Select(node => node.ToString()).ToArray());

        var capability = Mapping(paths, "/api/v1/ai/activity-summary/capability");
        var capabilityGet = Mapping(capability, "get");
        Assert.Equal("getActivitySummaryCapability", Scalar(capabilityGet, "operationId"));
        Assert.Equal("#/components/schemas/ActivitySummaryCapability",
            Scalar(Mapping(Mapping(Mapping(Mapping(Mapping(capabilityGet, "responses"), "200"), "content"), "application/json"), "schema"), "$ref"));

        var responseSchema = Mapping(schemas, "ActivitySummaryProposal");
        Assert.Equal(["summary"], Sequence(responseSchema, "required").Children.Select(node => node.ToString()));
        Assert.Equal("2000", Scalar(Mapping(Mapping(responseSchema, "properties"), "summary"), "maxLength"));

        var responses = Mapping(operation, "responses");
        foreach (var status in new[] { "200", "400", "401", "403", "413", "422", "429", "502", "503", "504" })
            Assert.Contains(responses.Children.Keys, key => key.ToString() == status);
    }

    [Fact]
    public void Mvp008_slice_one_contract_defines_commitment_lifecycle_and_scope_separation()
    {
        var document = LoadContract();
        var paths = Assert.IsType<YamlMappingNode>(document[new YamlScalarNode("paths")]);
        var components = Assert.IsType<YamlMappingNode>(document[new YamlScalarNode("components")]);
        var schemas = Mapping(components, "schemas");
        var collection = Mapping(paths, "/api/v1/commitments");
        var detail = Mapping(paths, "/api/v1/commitments/{commitmentId}");

        Assert.Equal("listCommitments", Scalar(Mapping(collection, "get"), "operationId"));
        Assert.Equal("createCommitment", Scalar(Mapping(collection, "post"), "operationId"));
        Assert.Equal("getCommitment", Scalar(Mapping(detail, "get"), "operationId"));
        Assert.Equal("updateCommitment", Scalar(Mapping(detail, "patch"), "operationId"));
        var delete = Mapping(detail, "delete");
        Assert.Equal("deleteCommitment", Scalar(delete, "operationId"));
        Assert.Contains(Sequence(delete, "security").Children,
            security => Assert.IsType<YamlMappingNode>(security).Children.Keys.Any(key => key.ToString() == "cookieAuth"));
        Assert.DoesNotContain(Sequence(delete, "security").Children,
            security => Assert.IsType<YamlMappingNode>(security).Children.Keys.Any(key => key.ToString() == "bearerAuth"));
        Assert.Contains(Sequence(delete, "parameters").Children,
            parameter => Scalar(Assert.IsType<YamlMappingNode>(parameter), "$ref") == "#/components/parameters/CommitmentIfMatch");
        var deleteResponses = Mapping(delete, "responses");
        Assert.Contains(deleteResponses.Children.Keys, key => key.ToString() == "204");
        Assert.Contains(deleteResponses.Children.Keys, key => key.ToString() == "403");
        Assert.Contains(deleteResponses.Children.Keys, key => key.ToString() == "412");
        Assert.Contains(deleteResponses.Children.Keys, key => key.ToString() == "428");

        var createParameters = Sequence(Mapping(collection, "post"), "parameters");
        Assert.Contains(createParameters.Children, parameter => Scalar(Assert.IsType<YamlMappingNode>(parameter), "$ref") == "#/components/parameters/CommitmentIdempotencyKey");
        var patchParameters = Sequence(Mapping(detail, "patch"), "parameters");
        Assert.Contains(patchParameters.Children, parameter => Scalar(Assert.IsType<YamlMappingNode>(parameter), "$ref") == "#/components/parameters/CommitmentIfMatch");
        Assert.Equal("#/components/responses/CommitmentConflict",
            Scalar(Assert.IsType<YamlMappingNode>(Mapping(Mapping(detail, "patch"), "responses")[new YamlScalarNode("409")]), "$ref"));

        var commitment = Mapping(schemas, "Commitment");
        var properties = Mapping(commitment, "properties");
        Assert.Equal("2000", Scalar(Mapping(properties, "description"), "maxLength"));
        Assert.Equal("date", Scalar(Mapping(properties, "dueDate"), "format"));
        Assert.Contains("assignedUserDisplayName", properties.Children.Keys.Select(key => key.ToString()));
        Assert.Contains("commitments.read", Sequence(Mapping(schemas, "IntegrationPermission"), "enum").Children.Select(node => node.ToString()));
        Assert.Contains("commitments.write", Sequence(Mapping(schemas, "IntegrationPermission"), "enum").Children.Select(node => node.ToString()));
        Assert.Equal(["TASK", "FOLLOW_UP", "DELIVERABLE", "OTHER"], Sequence(Mapping(schemas, "CommitmentCategory"), "enum").Children.Select(node => node.ToString()).ToArray());
        Assert.Equal(["OPEN", "COMPLETED", "CANCELLED"], Sequence(Mapping(schemas, "CommitmentStatus"), "enum").Children.Select(node => node.ToString()).ToArray());
        Assert.Contains("description", Sequence(Mapping(schemas, "CreateCommitmentRequest"), "required").Children.Select(node => node.ToString()));
        Assert.Contains("assignedUserId", Sequence(Mapping(schemas, "CreateCommitmentRequest"), "required").Children.Select(node => node.ToString()));

        var mergePatchProperties = Mapping(Mapping(schemas, "CommitmentMergePatch"), "properties");
        Assert.Equal("string", Scalar(Mapping(mergePatchProperties, "description"), "type"));
        Assert.Equal("string", Scalar(Mapping(mergePatchProperties, "assignedUserId"), "type"));
        Assert.DoesNotContain("null", SequenceType(Mapping(mergePatchProperties, "description")));
        Assert.DoesNotContain("null", SequenceType(Mapping(mergePatchProperties, "assignedUserId")));
    }

    [Fact]
    public void Mvp010_contract_exposes_owner_private_job_create_read_list_and_manual_retry()
    {
        var document = LoadContract();
        var paths = Assert.IsType<YamlMappingNode>(document[new YamlScalarNode("paths")]);
        var schemas = Mapping(Mapping(document, "components"), "schemas");
        var collection = Mapping(paths, "/api/v1/ai-jobs");
        var detail = Mapping(paths, "/api/v1/ai-jobs/{jobId}");
        var retryPath = Mapping(paths, "/api/v1/ai-jobs/{jobId}/retry");
        var list = Mapping(collection, "get");
        var create = Mapping(collection, "post");
        var get = Mapping(detail, "get");
        var retry = Mapping(retryPath, "post");

        Assert.Equal("listAiJobs", Scalar(list, "operationId"));
        Assert.Equal("createAiJob", Scalar(create, "operationId"));
        Assert.Equal("getAiJob", Scalar(get, "operationId"));
        Assert.Equal("retryAiJob", Scalar(retry, "operationId"));

        foreach (var operation in new[] { list, create, get, retry })
        {
            var security = Sequence(operation, "security");
            Assert.Single(security.Children);
            var requirement = Assert.IsType<YamlMappingNode>(security.Children.Single());
            Assert.Contains(requirement.Children.Keys, key => key.ToString() == "cookieAuth");
            Assert.DoesNotContain(requirement.Children.Keys, key => key.ToString() == "bearerAuth");
        }

        var createParameters = Sequence(create, "parameters");
        Assert.Contains(createParameters.Children, parameter => Scalar(Assert.IsType<YamlMappingNode>(parameter), "$ref") == "#/components/parameters/CsrfHeader");
        Assert.Contains(createParameters.Children, parameter => Scalar(Assert.IsType<YamlMappingNode>(parameter), "$ref") == "#/components/parameters/AiJobIdempotencyKey");
        Assert.Contains("exactly the order supplied in clipIds", Scalar(create, "description"), StringComparison.Ordinal);
        Assert.Contains("Reordering the clips with the same key conflicts", Scalar(create, "description"), StringComparison.Ordinal);
        Assert.Contains("A distinct idempotency key may intentionally create a separate job", Scalar(create, "description"), StringComparison.Ordinal);
        Assert.Contains("previous job results and proposals unchanged", Scalar(create, "description"), StringComparison.Ordinal);
        Assert.Contains("ai_job_source_already_processing", Scalar(create, "description"), StringComparison.Ordinal);
        Assert.Contains("600 seconds by default", Scalar(create, "description"), StringComparison.Ordinal);
        Assert.Contains("ai_job_source_duration_exceeded", Scalar(create, "description"), StringComparison.Ordinal);
        var createResponses = Mapping(create, "responses");
        Assert.Contains(createResponses.Children.Keys, key => key.ToString() == "202");
        Assert.Contains(createResponses.Children.Keys, key => key.ToString() == "200");
        Assert.Contains(createResponses.Children.Keys, key => key.ToString() == "429");
        Assert.DoesNotContain(Mapping(list, "responses").Children.Keys, key => key.ToString() == "429");
        Assert.DoesNotContain(Mapping(get, "responses").Children.Keys, key => key.ToString() == "429");
        AssertNoStoreHeader(list, "200");
        AssertNoStoreHeader(create, "202");
        AssertNoStoreHeader(create, "200");
        AssertNoStoreHeader(get, "200");

        var retryParameters = Sequence(retry, "parameters");
        Assert.Contains(retryParameters.Children, parameter => Scalar(Assert.IsType<YamlMappingNode>(parameter), "$ref") == "#/components/parameters/CsrfHeader");
        Assert.Contains(retryParameters.Children, parameter => Scalar(Assert.IsType<YamlMappingNode>(parameter), "$ref") == "#/components/parameters/AiJobRetryIdempotencyKey");
        var retryRequest = Mapping(schemas, "AiJobRetryRequest");
        Assert.Contains("expectedExecutionNumber", Sequence(retryRequest, "required").Children.Select(node => node.ToString()));
        Assert.Contains("three total automatic claims", Scalar(retry, "description"), StringComparison.Ordinal);
        Assert.Contains("ai_job_source_duration_exceeded", Scalar(retry, "description"), StringComparison.Ordinal);
        Assert.Contains("without queuing another execution", Scalar(retry, "description"), StringComparison.Ordinal);
        Assert.Contains("ai_job_source_already_processing", Scalar(retry, "description"), StringComparison.Ordinal);
        var retryResponses = Mapping(retry, "responses");
        Assert.Contains(retryResponses.Children.Keys, key => key.ToString() == "202");
        Assert.Contains(retryResponses.Children.Keys, key => key.ToString() == "200");
        Assert.Contains(retryResponses.Children.Keys, key => key.ToString() == "409");
        Assert.Contains(retryResponses.Children.Keys, key => key.ToString() == "429");
        AssertNoStoreHeader(retry, "202");
        AssertNoStoreHeader(retry, "200");

        var request = Mapping(schemas, "AiJobCreateRequest");
        Assert.Contains("privateNoteId", Sequence(request, "required").Children.Select(node => node.ToString()));
        Assert.Contains("clipIds", Sequence(request, "required").Children.Select(node => node.ToString()));
        var clipIds = Mapping(Mapping(request, "properties"), "clipIds");
        Assert.Equal("1", Scalar(clipIds, "minItems"));
        Assert.Equal("12", Scalar(clipIds, "maxItems"));
        Assert.Equal("true", Scalar(clipIds, "uniqueItems"));
        Assert.Contains("preserves this exact order", Scalar(clipIds, "description"), StringComparison.Ordinal);
        Assert.Equal(["PENDING", "PROCESSING", "COMPLETED", "FAILED"], Sequence(Mapping(schemas, "AiJobStatus"), "enum").Children.Select(node => node.ToString()));
        var responseProperties = Mapping(Mapping(schemas, "AiJobResponse"), "properties");
        Assert.DoesNotContain("ownerUserId", responseProperties.Children.Keys.Select(key => key.ToString()), StringComparer.Ordinal);
        Assert.Contains(responseProperties.Children.Keys, key => key.ToString() == "result");
        Assert.Contains(responseProperties.Children.Keys, key => key.ToString() == "executionNumber");
        Assert.Contains(responseProperties.Children.Keys, key => key.ToString() == "automaticAttemptsInExecution");
        Assert.Contains(responseProperties.Children.Keys, key => key.ToString() == "lastFailureCode");
        var resultUnion = Sequence(Mapping(responseProperties, "result"), "oneOf");
        Assert.Contains(resultUnion.Children, variant =>
            Scalar(Assert.IsType<YamlMappingNode>(variant), "$ref") == "#/components/schemas/AiJobMultiClipResult");
        var resultProperties = Mapping(Mapping(schemas, "AiJobResult"), "properties");
        Assert.Contains("schemaVersion", resultProperties.Children.Keys.Select(key => key.ToString()));
        Assert.Contains("source", resultProperties.Children.Keys.Select(key => key.ToString()));
        Assert.DoesNotContain("storageKey", resultProperties.Children.Keys.Select(key => key.ToString()), StringComparer.OrdinalIgnoreCase);

        var multiClipResult = Mapping(schemas, "AiJobMultiClipResult");
        var multiClipResultVariants = Sequence(multiClipResult, "oneOf");
        Assert.Contains(multiClipResultVariants.Children, variant =>
            Scalar(Assert.IsType<YamlMappingNode>(variant), "$ref") == "#/components/schemas/AiJobMultiClipResultV2");
        Assert.Contains(multiClipResultVariants.Children, variant =>
            Scalar(Assert.IsType<YamlMappingNode>(variant), "$ref") == "#/components/schemas/AiJobMultiClipResultV3");
        var multiClipResultV2 = Mapping(schemas, "AiJobMultiClipResultV2");
        var multiClipResultV2Properties = Mapping(multiClipResultV2, "properties");
        Assert.Equal("2", Sequence(Mapping(multiClipResultV2Properties, "schemaVersion"), "enum")
            .Children.Single().ToString());
        Assert.Contains("transcriptions", multiClipResultV2Properties.Children.Keys.Select(key => key.ToString()));
        var multiClipResultV3 = Mapping(schemas, "AiJobMultiClipResultV3");
        var multiClipResultV3Properties = Mapping(multiClipResultV3, "properties");
        Assert.Equal("3", Sequence(Mapping(multiClipResultV3Properties, "schemaVersion"), "enum")
            .Children.Single().ToString());
        Assert.Contains("warnings", Sequence(multiClipResultV3, "required").Children.Select(node => node.ToString()));
        Assert.Contains("unverified_extraction_items_omitted",
            Sequence(Mapping(schemas, "AiJobResultWarningCode"), "enum").Children.Select(node => node.ToString()));
        var multiClipSourceProperties = Mapping(Mapping(schemas, "AiJobMultiClipSource"), "properties");
        Assert.Contains("sourceFingerprint", multiClipSourceProperties.Children.Keys.Select(key => key.ToString()));
        Assert.Equal("^[a-f0-9]{64}$", Scalar(Mapping(multiClipSourceProperties, "sourceFingerprint"), "pattern"));
        var extractionSchema = Mapping(schemas, "AiJobStructuredExtraction");
        var extractionVariants = Sequence(extractionSchema, "oneOf");
        Assert.Contains(extractionVariants.Children, variant =>
            Scalar(Assert.IsType<YamlMappingNode>(variant), "$ref") == "#/components/schemas/AiJobStructuredExtractionV1");
        Assert.Contains(extractionVariants.Children, variant =>
            Scalar(Assert.IsType<YamlMappingNode>(variant), "$ref") == "#/components/schemas/AiJobStructuredExtractionV2");
        Assert.Contains(extractionVariants.Children, variant =>
            Scalar(Assert.IsType<YamlMappingNode>(variant), "$ref") == "#/components/schemas/AiJobStructuredExtractionV3");

        var historicalExtraction = Mapping(schemas, "AiJobStructuredExtractionV1");
        Assert.Equal("1", Sequence(Mapping(Mapping(historicalExtraction, "properties"), "schemaVersion"), "enum")
            .Children.Single().ToString());

        var currentExtraction = Mapping(schemas, "AiJobStructuredExtractionV2");
        var extractionProperties = Mapping(currentExtraction, "properties");
        Assert.Equal("2", Sequence(Mapping(extractionProperties, "schemaVersion"), "enum").Children.Single().ToString());
        Assert.Contains("summary", extractionProperties.Children.Keys.Select(key => key.ToString()));
        Assert.Contains("keyPoints", extractionProperties.Children.Keys.Select(key => key.ToString()));
        Assert.Contains("items", extractionProperties.Children.Keys.Select(key => key.ToString()));
        Assert.Contains("promptVersion", extractionProperties.Children.Keys.Select(key => key.ToString()));
        var extractedItem = Mapping(schemas, "AiJobExtractedCommercialItem");
        var itemProperties = Mapping(extractedItem, "properties");
        Assert.Equal(new[] { "kind", "text", "evidence", "certainty", "clipId" },
            itemProperties.Children.Keys.Select(key => key.ToString()).ToArray());
        var kinds = Sequence(Mapping(itemProperties, "kind"), "enum").Children.Select(node => node.ToString());
        Assert.Contains("CUSTOMER_NEED", kinds);
        Assert.Contains("PRODUCT_MENTION", kinds);
        Assert.Contains("COMPETITOR_MENTION", kinds);

        var currentSemanticExtraction = Mapping(schemas, "AiJobStructuredExtractionV3");
        var semanticProperties = Mapping(currentSemanticExtraction, "properties");
        Assert.Equal("3", Sequence(Mapping(semanticProperties, "schemaVersion"), "enum").Children.Single().ToString());
        var semanticItem = Mapping(schemas, "AiJobExtractedCommercialItemV3");
        var semanticItemProperties = Mapping(semanticItem, "properties");
        Assert.Contains("interpretation", Sequence(semanticItem, "required").Children.Select(node => node.ToString()));
        Assert.Contains("INFERRED", Sequence(Mapping(semanticItemProperties, "certainty"), "enum").Children.Select(node => node.ToString()));
        Assert.Contains("COMMERCIAL_SIGNAL", Sequence(Mapping(semanticItemProperties, "kind"), "enum").Children.Select(node => node.ToString()));
        Assert.Contains("relatedItemIndex", Mapping(Mapping(schemas, "AiJobTemporalInterpretation"), "properties").Children.Keys.Select(key => key.ToString()));
        Assert.Contains("actorRole", Mapping(Mapping(schemas, "AiJobCommercialInterpretation"), "properties").Children.Keys.Select(key => key.ToString()));
        var proposalTemporal = Mapping(schemas, "AiProposalTemporalSuggestion");
        var proposalTemporalProperties = Mapping(proposalTemporal, "properties");
        Assert.Contains("timeRole", proposalTemporalProperties.Children.Keys.Select(key => key.ToString()));
        Assert.Contains("confirmedDateLocal", proposalTemporalProperties.Children.Keys.Select(key => key.ToString()));
        Assert.Contains("confirmedLocalTime", proposalTemporalProperties.Children.Keys.Select(key => key.ToString()));
        foreach (var property in new[] { "warningCode", "alternativeDateLocal", "referenceDateLocal", "contextualMonthYear", "confidence", "dateKind", "explanation", "explanationMessages", "referenceSource" })
        {
            Assert.Contains(property, proposalTemporalProperties.Children.Keys.Select(key => key.ToString()));
            Assert.Equal("true", Scalar(Mapping(proposalTemporalProperties, property), "readOnly"));
            Assert.DoesNotContain(property, Sequence(proposalTemporal, "required").Children.Select(node => node.ToString()));
        }
        var explanationMessages = Mapping(proposalTemporalProperties, "explanationMessages");
        Assert.Equal("4", Scalar(explanationMessages, "maxItems"));
        Assert.Equal("#/components/schemas/AiProposalTemporalExplanation", Scalar(Mapping(explanationMessages, "items"), "$ref"));
        var explanation = Mapping(schemas, "AiProposalTemporalExplanation");
        Assert.Equal("false", Scalar(explanation, "additionalProperties"));
        Assert.Equal("code", Sequence(explanation, "required").Children.Single().ToString());
        Assert.Equal(new[] { "7", "14", "null" }, Sequence(Mapping(Mapping(explanation, "properties"), "days"), "enum")
            .Children.Select(node => node.ToString()).ToArray());
        Assert.Contains("temporal_link_unresolved", Sequence(Mapping(schemas, "AiJobResultWarningCode"), "enum").Children.Select(node => node.ToString()));
        var proposalResultSchemaVersion = Mapping(Mapping(Mapping(schemas, "AiProposal"), "properties"), "resultSchemaVersion");
        Assert.Equal(new[] { "1", "2", "3" }, Sequence(proposalResultSchemaVersion, "enum")
            .Children.Select(node => node.ToString()).ToArray());
        var confirmationReceipt = Mapping(schemas, "AiProposalConfirmationReceipt");
        Assert.Contains("confirmedTemporalValues", Mapping(confirmationReceipt, "properties").Children.Keys.Select(key => key.ToString()));
        Assert.Contains("sourceItemId", Mapping(Mapping(schemas, "AiProposalConfirmedTemporalValue"), "properties").Children.Keys.Select(key => key.ToString()));
    }

    [Fact]
    public void Mvp012_contract_defines_private_proposal_lifecycle_and_read_only_creation_origin()
    {
        var document = LoadContract();
        var paths = Mapping(document, "paths");
        foreach (var path in new[]
                 {
                     "/api/v1/ai-jobs/{jobId}/proposal",
                     "/api/v1/ai-proposals",
                     "/api/v1/ai-proposals/{proposalId}",
                     "/api/v1/ai-proposals/{proposalId}/confirm",
                     "/api/v1/ai-proposals/{proposalId}/discard",
                     "/api/v1/ai-proposals/{proposalId}/restore"
                 })
            Assert.Contains(paths.Children.Keys, key => key.ToString() == path);

        AssertNoStoreHeader(Mapping(Mapping(paths, "/api/v1/ai-jobs/{jobId}/proposal"), "post"), "201");
        AssertNoStoreHeader(Mapping(Mapping(paths, "/api/v1/ai-proposals"), "get"), "200");
        var proposalPath = Mapping(paths, "/api/v1/ai-proposals/{proposalId}");
        AssertNoStoreHeader(Mapping(proposalPath, "get"), "200");
        AssertNoStoreHeader(Mapping(proposalPath, "patch"), "200");
        AssertNoStoreHeader(Mapping(Mapping(paths, "/api/v1/ai-proposals/{proposalId}/confirm"), "post"), "200");
        AssertNoStoreHeader(Mapping(Mapping(paths, "/api/v1/ai-proposals/{proposalId}/discard"), "post"), "200");
        AssertNoStoreHeader(Mapping(Mapping(paths, "/api/v1/ai-proposals/{proposalId}/restore"), "post"), "200");

        var schemas = Mapping(Mapping(document, "components"), "schemas");
        Assert.Equal(["STANDARD", "HUMAN_CONFIRMED_AI_PROPOSAL"],
            Sequence(Mapping(schemas, "CreationOrigin"), "enum").Children.Select(node => node.ToString()));
        foreach (var schemaName in new[] { "Activity", "Commitment" })
        {
            var property = Mapping(Mapping(Mapping(schemas, schemaName), "properties"), "creationOrigin");
            Assert.Equal("true", Scalar(property, "readOnly"));
            Assert.Equal("#/components/schemas/CreationOrigin", Scalar(property, "$ref"));
        }

        var listItems = Mapping(Mapping(Mapping(schemas, "AiProposalListResponse"), "properties"), "items");
        Assert.Equal("#/components/schemas/AiProposalListItem", Scalar(Mapping(listItems, "items"), "$ref"));
        var sourceItemProperties = Mapping(Mapping(schemas, "AiProposalSourceItem"), "properties");
        foreach (var property in new[] { "itemId", "evidence", "certainty", "clipId" })
            Assert.Contains(sourceItemProperties.Children.Keys, key => key.ToString() == property);
        Assert.Contains("SAME_SENTENCE_YEAR_INHERITED",
            Sequence(Mapping(schemas, "AiProposalTemporalBasis"), "enum").Children.Select(node => node.ToString()));
    }

    [Fact]
    public void Mvp0122_contract_defines_bounded_authorized_text_and_transient_voice_queries()
    {
        var document = LoadContract();
        var paths = Mapping(document, "paths");
        var textPath = Mapping(paths, "/api/v1/assistant/queries");
        var voicePath = Mapping(paths, "/api/v1/assistant/queries/voice");
        var text = Mapping(textPath, "post");
        var voice = Mapping(voicePath, "post");
        Assert.Equal("queryAssistant", Scalar(text, "operationId"));
        Assert.Equal("queryAssistantByVoice", Scalar(voice, "operationId"));
        AssertNoStoreHeader(text, "200");
        AssertNoStoreHeader(voice, "200");
        Assert.Contains(Sequence(text, "security").Children, item => item.ToString().Contains("cookieAuth", StringComparison.Ordinal));
        Assert.Contains(Sequence(text, "parameters").Children, item => Scalar(Assert.IsType<YamlMappingNode>(item), "$ref") == "#/components/parameters/ConditionalCsrfHeader");

        var schemas = Mapping(Mapping(document, "components"), "schemas");
        var queryRequest = Mapping(schemas, "AssistantQueryRequest");
        var queryRequestProperties = Mapping(queryRequest, "properties");
        Assert.Equal("2000", Scalar(Mapping(queryRequestProperties, "queryText"), "maxLength"));
        var semanticContext = Mapping(queryRequestProperties, "conversationContext");
        var semanticContextReference = Assert.IsType<YamlMappingNode>(Sequence(semanticContext, "allOf").Children.Single());
        Assert.Equal("#/components/schemas/AssistantQueryConversationContext", Scalar(semanticContextReference, "$ref"));
        var semanticContextSchema = Mapping(schemas, "AssistantQueryConversationContext");
        var contextProperties = Mapping(semanticContextSchema, "properties");
        foreach (var property in new[] { "overdueOnly", "customerFilterId", "rangeKind", "rangeDirection", "rangeUnit", "rangeAmount" })
            Assert.Contains(contextProperties.Children.Keys, key => key.ToString() == property);
        var customerReferences = Mapping(contextProperties, "customerReferences");
        Assert.Equal("10", Scalar(customerReferences, "maxItems"));
        Assert.Equal("#/components/schemas/AssistantQueryCustomerReference", Scalar(Mapping(customerReferences, "items"), "$ref"));
        var recentExchanges = Mapping(contextProperties, "recentExchanges");
        Assert.Equal("5", Scalar(recentExchanges, "maxItems"));
        Assert.Equal("#/components/schemas/AssistantQueryExchangeSummary", Scalar(Mapping(recentExchanges, "items"), "$ref"));
        var requiredContextFields = Sequence(semanticContextSchema, "required").Children.Select(node => node.ToString());
        Assert.DoesNotContain("recentExchanges", requiredContextFields);
        foreach (var field in new[] { "unrestrictedPeriod", "titleSearch", "resultLimit", "sortOrder" })
        {
            Assert.Contains(contextProperties.Children.Keys, key => key.ToString() == field);
            Assert.DoesNotContain(field, requiredContextFields);
        }
        Assert.Equal("120", Scalar(Mapping(contextProperties, "titleSearch"), "maxLength"));
        Assert.Equal("25", Scalar(Mapping(contextProperties, "resultLimit"), "maximum"));
        Assert.DoesNotContain("pendingCustomerSelection", requiredContextFields);
        var response = Mapping(schemas, "AssistantQueryResponse");
        Assert.Equal(2, Sequence(Mapping(Mapping(response, "properties"), "conversationContext"), "oneOf").Children.Count);
        Assert.Equal(2, Sequence(Mapping(Mapping(response, "properties"), "appliedPeriod"), "oneOf").Children.Count);
        Assert.Contains("CAPABILITY_DISCOVERY", Sequence(Mapping(Mapping(response, "properties"), "intent"), "enum").Children.Select(node => node.ToString()));
        Assert.Contains("UPCOMING_ACTIVITIES", Sequence(Mapping(Mapping(response, "properties"), "intent"), "enum").Children.Select(node => node.ToString()));
        Assert.Contains("RECENT_CALLS", Sequence(Mapping(Mapping(response, "properties"), "intent"), "enum").Children.Select(node => node.ToString()));
        Assert.Contains("CUSTOMER_LAST_CALL", Sequence(Mapping(Mapping(response, "properties"), "intent"), "enum").Children.Select(node => node.ToString()));
        Assert.Contains("TEMPORAL_REFERENCE_UNRESOLVED", Sequence(Mapping(Mapping(response, "properties"), "clarificationCode"), "enum").Children.Select(node => node.ToString()));
        Assert.Contains("CUSTOMER_LAST_VISIT", Sequence(Mapping(Mapping(response, "properties"), "intent"), "enum").Children.Select(node => node.ToString()));
        Assert.Contains("CUSTOMER_ACTIVITY_GAPS", Sequence(Mapping(Mapping(response, "properties"), "intent"), "enum").Children.Select(node => node.ToString()));
        var item = Mapping(schemas, "AssistantQueryItem");
        var itemProperties = Mapping(item, "properties");
        Assert.Contains("recordId", itemProperties.Children.Keys.Select(key => key.ToString()));
        Assert.Contains("customerId", itemProperties.Children.Keys.Select(key => key.ToString()));
        Assert.DoesNotContain("privateNoteId", itemProperties.Children.Keys.Select(key => key.ToString()), StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain("aiJobId", itemProperties.Children.Keys.Select(key => key.ToString()), StringComparer.OrdinalIgnoreCase);

        var voiceRequest = Mapping(Mapping(Mapping(voice, "requestBody"), "content"), "multipart/form-data");
        Assert.Equal("#/components/schemas/AssistantQueryVoiceRequest", Scalar(Mapping(voiceRequest, "schema"), "$ref"));
        var voiceSchema = Mapping(schemas, "AssistantQueryVoiceRequest");
        var voiceProperties = Mapping(voiceSchema, "properties");
        Assert.Equal("binary", Scalar(Mapping(voiceProperties, "audio"), "format"));
        var voiceSemanticContext = Mapping(voiceProperties, "conversationContext");
        Assert.Equal("string", Scalar(voiceSemanticContext, "type"));
        Assert.Equal("application/json", Scalar(voiceSemanticContext, "contentMediaType"));
        var voiceResponses = Mapping(voice, "responses");
        foreach (var status in new[] { "422", "502", "503", "504" }) AssertNoStoreHeader(voice, status);
        var transcriptError = Mapping(Mapping(Mapping(Mapping(voiceResponses, "502"), "content"), "application/problem+json"), "schema");
        Assert.Equal("#/components/schemas/ProblemDetails", Scalar(transcriptError, "$ref"));
        var problemDetails = Mapping(schemas, "ProblemDetails");
        var problemTranscript = Mapping(Mapping(problemDetails, "properties"), "transcribedQueryText");
        Assert.Equal("2000", Scalar(problemTranscript, "maxLength"));
        Assert.Contains("never stored or logged", Scalar(problemTranscript, "description") ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        var voiceContent = Mapping(Mapping(Mapping(voice, "responses"), "200"), "content");
        var voiceResponse = Mapping(Mapping(voiceContent, "application/json"), "schema");
        Assert.Equal("#/components/schemas/AssistantQueryResponse", Scalar(voiceResponse, "$ref"));
    }
    private static YamlMappingNode LoadContract()
    {
        var root = FindRepositoryRoot();
        var contractPath = Path.Combine(root, "contracts", "openapi", "dictatia-v1.yaml");
        using var reader = new StreamReader(contractPath);
        var yaml = new YamlStream();
        yaml.Load(reader);
        return Assert.IsType<YamlMappingNode>(yaml.Documents.Single().RootNode);
    }

    private static YamlMappingNode Mapping(YamlMappingNode parent, string key)
    {
        return Assert.IsType<YamlMappingNode>(parent[new YamlScalarNode(key)]);
    }

    private static void AssertNoStoreHeader(YamlMappingNode operation, string status)
    {
        var headerSchema = Mapping(Mapping(Mapping(Mapping(operation, "responses"), status), "headers"), "Cache-Control");
        Assert.Equal("no-store", Scalar(Mapping(headerSchema, "schema"), "enum") ??
            Sequence(Mapping(headerSchema, "schema"), "enum").Children.Single().ToString());
    }

    private static YamlSequenceNode Sequence(YamlMappingNode parent, string key)
    {
        return Assert.IsType<YamlSequenceNode>(parent[new YamlScalarNode(key)]);
    }

    private static string? Scalar(YamlMappingNode parent, string key)
    {
        var entry = parent.Children.FirstOrDefault(pair => pair.Key.ToString() == key);
        return (entry.Value as YamlScalarNode)?.Value;
    }

    private static IEnumerable<string> SequenceType(YamlMappingNode parent)
    {
        var type = parent.Children.FirstOrDefault(pair => pair.Key.ToString() == "type").Value as YamlSequenceNode;
        return type?.Children.Select(node => node.ToString()) ?? [];
    }

    private static string FindRepositoryRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null && !File.Exists(Path.Combine(current.FullName, "Dictatia.slnx")))
        {
            current = current.Parent;
        }

        return current?.FullName ?? throw new DirectoryNotFoundException("Repository root was not found.");
    }
}
