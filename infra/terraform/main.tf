# =============================================================================
# Root orchestration – wires all modules and handles cross-module dependencies
# =============================================================================

# ---------------------------------------------------------------------------
# Locals
# ---------------------------------------------------------------------------

locals {
  workload_token   = lower(replace(var.workload_name, "/[^a-z0-9]/", ""))
  name_prefix      = var.workload_name
  apim_resource_id = "/subscriptions/${var.subscription_id}/resourceGroups/${azurerm_resource_group.this.name}/providers/Microsoft.ApiManagement/service/${local.name_prefix}-apim"
  tags = {
    workload   = var.workload_name
    managed_by = "terraform"
  }
}

# ---------------------------------------------------------------------------
# Data sources
# ---------------------------------------------------------------------------

data "azurerm_client_config" "current" {}

# ---------------------------------------------------------------------------
# Resource Group
# ---------------------------------------------------------------------------

resource "azurerm_resource_group" "this" {
  name     = "${local.name_prefix}-rg"
  location = var.location
  tags     = local.tags
}

# =============================================================================
# Modules – ordered by dependency graph
# =============================================================================

# ---------------------------------------------------------------------------
# 1. Monitoring (depends on: resource group)
# ---------------------------------------------------------------------------

module "monitoring" {
  source = "./modules/monitoring"

  name_prefix         = local.name_prefix
  location            = azurerm_resource_group.this.location
  resource_group_name = azurerm_resource_group.this.name
  tags                = local.tags
}

# ---------------------------------------------------------------------------
# 2. Data (depends on: resource group)
#    NOTE: container_app_principal_id is "" here to break the circular
#    dependency with compute. The Redis access policy is created as a
#    standalone resource below once both modules exist.
# ---------------------------------------------------------------------------

module "data" {
  source = "./modules/data"

  name_prefix                = local.name_prefix
  location                   = azurerm_resource_group.this.location
  resource_group_name        = azurerm_resource_group.this.name
  container_app_principal_id = ""
  tags                       = local.tags
}

# ---------------------------------------------------------------------------
# 3. AI Services (depends on: resource group)
# ---------------------------------------------------------------------------

module "ai_services" {
  source = "./modules/ai_services"

  name                = "${local.name_prefix}-ai"
  location            = azurerm_resource_group.this.location
  resource_group_name = azurerm_resource_group.this.name
  deployments         = var.ai_deployments
  tags                = local.tags
}

# ---------------------------------------------------------------------------
# 4. Identity (no Azure resource dependencies)
# ---------------------------------------------------------------------------

module "identity" {
  source = "./modules/identity"

  tags = local.tags
}

# ---------------------------------------------------------------------------
# 5. Compute (depends on: monitoring, data, ai_services, identity)
# ---------------------------------------------------------------------------

module "compute" {
  source = "./modules/compute"

  name_prefix                         = local.name_prefix
  location                            = azurerm_resource_group.this.location
  resource_group_name                 = azurerm_resource_group.this.name
  subscription_id                     = var.subscription_id
  log_analytics_workspace_id          = module.monitoring.log_analytics_workspace_id
  log_analytics_workspace_customer_id = module.monitoring.log_analytics_workspace_customer_id
  log_analytics_workspace_shared_key  = module.monitoring.log_analytics_workspace_shared_key
  redis_hostname                      = module.data.redis_hostname
  redis_port                          = module.data.redis_port
  cosmos_endpoint                     = module.data.cosmos_endpoint
  ai_service_endpoint                 = module.ai_services.endpoint
  apim_resource_id                    = local.apim_resource_id
  app_insights_connection_string      = module.monitoring.app_insights_connection_string
  purview_client_app_id               = var.purview_client_app_id
  entra_tenant_id                     = module.identity.tenant_id
  api_app_id                          = module.identity.api_app_id
  gateway_app_id                      = module.identity.gateway_app_id
  # Computed from the APIM naming convention to avoid a compute <-> gateway cycle
  foundry_gateway_url                 = "https://${local.name_prefix}-apim.azure-api.net/jwt/openai"
  container_image                     = var.container_image
  tags                                = local.tags
}

# ---------------------------------------------------------------------------
# 6. Gateway (depends on: ai_services, compute, identity)
# ---------------------------------------------------------------------------

module "gateway" {
  source = "./modules/gateway"

  name_prefix                      = local.name_prefix
  location                         = azurerm_resource_group.this.location
  resource_group_name              = azurerm_resource_group.this.name
  sku                              = var.apim_sku
  publisher_email                  = var.apim_publisher_email
  publisher_name                   = var.apim_publisher_name
  api_spec_url                     = var.openai_api_spec_url
  ai_service_endpoint              = module.ai_services.endpoint
  ai_service_id                    = module.ai_services.id
  container_app_fqdn               = module.compute.container_app_fqdn
  container_app_id                 = module.compute.container_app_id
  container_app_principal_id       = module.compute.container_app_principal_id
  create_container_app_role        = true
  api_app_id                       = module.identity.api_app_id
  gateway_app_id                   = module.identity.gateway_app_id
  tenant_id                        = module.identity.tenant_id
  key_vault_id                     = module.compute.key_vault_id
  enable_jwt                       = var.enable_jwt
  enable_keys                      = var.enable_keys
  jwt_policy_xml_path              = "${path.module}/../../policies/entra-jwt-policy.xml"
  subscription_key_policy_xml_path = "${path.module}/../../policies/subscription-key-policy.xml"
  tags                             = local.tags
}

# =============================================================================
# Cross-module resources
# =============================================================================

# ---------------------------------------------------------------------------
# SPA redirect URI for the AI Policy UI on the Container App
# Set via deploy-container.ps1 post-deploy script to avoid AzureAD provider
# eventual-consistency issues where Terraform state records success but the
# redirect URIs don't persist in Entra ID.
# ---------------------------------------------------------------------------

# ---------------------------------------------------------------------------
# Redis access policy for Container App managed identity
# (breaks circular dependency between data ↔ compute)
# ---------------------------------------------------------------------------

resource "azapi_resource" "redis_container_app_access" {
  type      = "Microsoft.Cache/redisEnterprise/databases/accessPolicyAssignments@2025-04-01"
  name      = "containerappDataOwner"
  parent_id = module.data.redis_database_id

  body = {
    properties = {
      accessPolicyName = "default"
      user = {
        objectId = module.compute.container_app_principal_id
      }
    }
  }
}

# ---------------------------------------------------------------------------
# Container App identity → Cosmos DB Data Contributor
# ---------------------------------------------------------------------------

resource "azurerm_cosmosdb_sql_role_assignment" "container_app_cosmos" {
  resource_group_name = azurerm_resource_group.this.name
  account_name        = module.data.cosmos_account_name
  role_definition_id  = "/subscriptions/${data.azurerm_subscription.current.subscription_id}/resourceGroups/${azurerm_resource_group.this.name}/providers/Microsoft.DocumentDB/databaseAccounts/${module.data.cosmos_account_name}/sqlRoleDefinitions/00000000-0000-0000-0000-000000000002"
  principal_id        = module.compute.container_app_principal_id
  scope               = "/subscriptions/${data.azurerm_subscription.current.subscription_id}/resourceGroups/${azurerm_resource_group.this.name}/providers/Microsoft.DocumentDB/databaseAccounts/${module.data.cosmos_account_name}"
}

# ---------------------------------------------------------------------------
# Container App identity → Cognitive Services OpenAI User on AI Services
# ---------------------------------------------------------------------------

resource "azurerm_role_assignment" "container_app_ai_services" {
  scope                = module.ai_services.id
  role_definition_name = "Cognitive Services OpenAI User"
  principal_id         = module.compute.container_app_principal_id
}

# ---------------------------------------------------------------------------
# Container App identity → Reader on AI Services (for deployment discovery via ARM)
# ---------------------------------------------------------------------------

resource "azurerm_role_assignment" "container_app_ai_services_reader" {
  scope                = module.ai_services.id
  role_definition_name = "Reader"
  principal_id         = module.compute.container_app_principal_id
}

# ---------------------------------------------------------------------------
# Container App identity → Log Analytics Reader (trace dashboard queries)
# ---------------------------------------------------------------------------

resource "azurerm_role_assignment" "container_app_log_analytics_reader" {
  scope                = module.monitoring.log_analytics_workspace_id
  role_definition_name = "Log Analytics Reader"
  principal_id         = module.compute.container_app_principal_id
}

# ---------------------------------------------------------------------------
# APIM managed identity → AIPolicy.Apim app role on the API app registration
# This allows the APIM policy to call the AI Policy API's precheck/log endpoints.
# ---------------------------------------------------------------------------

resource "azuread_app_role_assignment" "apim_aipolicy_role" {
  app_role_id         = module.identity.role_apim_id
  principal_object_id = module.gateway.apim_principal_id
  resource_object_id  = module.identity.api_sp_id
}

# ---------------------------------------------------------------------------
# Data source for subscription (used in Cosmos role assignment scope)
# ---------------------------------------------------------------------------

data "azurerm_subscription" "current" {}

# =============================================================================
# Dashboard UI environment file
# =============================================================================

resource "local_file" "ui_env" {
  filename = "${path.module}/../../src/aipolicyengine-ui/.env.production.local"
  content  = <<-EOT
# Auto-generated by Terraform
VITE_AZURE_TENANT_ID=${module.identity.tenant_id}
VITE_AZURE_CLIENT_ID=${module.identity.api_app_id}
VITE_AZURE_API_APP_ID=${module.identity.api_app_id}
VITE_AZURE_SCOPE=api://${module.identity.api_app_id}/access_as_user
VITE_API_URL=https://${module.compute.container_app_fqdn}
  EOT
}

# =============================================================================
# Demo environment file
# =============================================================================

resource "local_file" "demo_env" {
  filename = "${path.module}/../../demo/.env.local"
  content  = <<-EOT
# Auto-generated by Terraform
DemoClient__TenantId=${module.identity.tenant_id}
DemoClient__SecondaryTenantId=${var.secondary_tenant_id}
DemoClient__ApiScope=api://${module.identity.gateway_app_id}/.default
DemoClient__ApimBase=${module.gateway.apim_gateway_url}/jwt
DemoClient__ApiVersion=2025-04-01-preview
DemoClient__AIPolicyBase=https://${module.compute.container_app_fqdn}
DemoClient__Clients__0__Name="AI Policy Sample Client"
DemoClient__Clients__0__AppId=${module.identity.client1_app_id}
DemoClient__Clients__0__Secret=${module.identity.client1_secret}
DemoClient__Clients__0__Plan=Enterprise
DemoClient__Clients__0__DeploymentId=gpt-4.1
DemoClient__Clients__0__TenantId=${module.identity.tenant_id}
DemoClient__Clients__1__Name="AI Policy Demo Client 2"
DemoClient__Clients__1__AppId=${module.identity.client2_app_id}
DemoClient__Clients__1__Secret=${module.identity.client2_secret}
DemoClient__Clients__1__Plan=Starter
DemoClient__Clients__1__DeploymentId=gpt-4.1-mini
DemoClient__Clients__1__TenantId=${module.identity.tenant_id}
DemoClient__AgentInstructions="You are a concise Azure platform assistant. Keep responses to one sentence."
DemoClient__Prompts__0="What is Azure API Management in one sentence?"
DemoClient__Prompts__1="Explain token-based billing in one sentence."
  EOT
}
