# Azure demo deployment (docs/azure.md, ADR 0012). State stays local and gitignored: the cluster is short-lived and
# destroyed after the evidence is collected. Authentication comes from `az login`; the subscription from
# ARM_SUBSCRIPTION_ID.
terraform {
  required_version = ">= 1.9"

  required_providers {
    azurerm = {
      source  = "hashicorp/azurerm"
      version = "= 5.16.0"
    }
    random = {
      source  = "hashicorp/random"
      version = "= 3.9.1"
    }
  }
}

provider "azurerm" {
  features {}
}
