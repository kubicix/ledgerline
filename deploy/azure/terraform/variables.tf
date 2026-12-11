variable "location" {
  description = "Azure region. westeurope refuses new customers (RequestDisallowedByAzure); the free-trial quota is 4 regional vCPUs."
  type        = string
  default     = "swedencentral"
}

variable "name_prefix" {
  description = "Prefix of every resource name."
  type        = string
  default     = "ledgerline"
}

variable "node_vm_size" {
  description = "Size of the single node (4 vCPU, 16 GiB, not credit-throttled). Fallback: Standard_D4as_v6."
  type        = string
  default     = "Standard_D4as_v5"
}

variable "kubernetes_version" {
  description = "AKS Kubernetes version, pinned (newest GA in westeurope and swedencentral on 2026-12-11)."
  type        = string
  default     = "1.37.2"
}
