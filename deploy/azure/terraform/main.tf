# The ACR name must be globally unique, hence the suffix.
resource "random_string" "suffix" {
  length  = 5
  lower   = true
  upper   = false
  numeric = true
  special = false
}

resource "azurerm_resource_group" "main" {
  name     = "rg-${var.name_prefix}-demo"
  location = var.location
}

resource "azurerm_container_registry" "main" {
  name                = "acr${var.name_prefix}${random_string.suffix.result}"
  resource_group_name = azurerm_resource_group.main.name
  location            = azurerm_resource_group.main.location
  sku                 = "Basic"
  admin_enabled       = false
}

# One node only: the whole 4-vCPU regional quota. No automatic upgrades, so no surge node is ever needed.
resource "azurerm_kubernetes_cluster" "main" {
  name                    = "aks-${var.name_prefix}-demo"
  location                = azurerm_resource_group.main.location
  resource_group_name     = azurerm_resource_group.main.name
  dns_prefix              = "aks-${var.name_prefix}-demo"
  kubernetes_version      = var.kubernetes_version
  sku_tier                = "Free"
  node_os_upgrade_channel = "None"

  default_node_pool {
    name       = "system"
    node_count = 1
    vm_size    = var.node_vm_size
  }

  # Manual: no node auto-provisioning, which could add nodes past the vCPU quota.
  node_provisioning_profile {
    mode = "Manual"
  }

  identity {
    type = "SystemAssigned"
  }

  network_profile {
    network_plugin      = "azure"
    network_plugin_mode = "overlay"
  }
}

# The kubelet pulls the images from the registry with its own identity (no registry admin user, no pull secret).
resource "azurerm_role_assignment" "acr_pull" {
  scope                            = azurerm_container_registry.main.id
  role_definition_name             = "AcrPull"
  principal_id                     = azurerm_kubernetes_cluster.main.kubelet_identity[0].object_id
  skip_service_principal_aad_check = true
}
