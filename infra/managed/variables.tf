variable "name" {
  description = "The cluster's name, and the prefix of everything else here."
  type        = string
  default     = "job-funnel-demo"
}

variable "region" {
  description = "The region, the same as infra/base's: the images come from its registry."
  type        = string
}

variable "kubernetes_version" {
  description = "EKS's Kubernetes version. Keep it in standard support (docs.aws.amazon.com/eks/latest/userguide/kubernetes-versions.html); extended support costs six times as much."
  type        = string
  default     = "1.35"
}

variable "vpc_cidr" {
  description = "The cluster's own network, apart from infra/base's."
  type        = string
  default     = "10.42.0.0/16"
}

variable "node_instance_type" {
  description = "The nodes' instance type. Two t3.large hold the data stores and the four services with room to spare."
  type        = string
  default     = "t3.large"
}

variable "node_count" {
  description = "How many nodes."
  type        = number
  default     = 2

  validation {
    condition     = var.node_count >= 1 && var.node_count <= 4
    error_message = "Between 1 and 4 nodes: a demonstration needs no more."
  }
}

variable "api_access_cidrs" {
  description = "Who may reach the cluster's Kubernetes API, besides the pipeline. The pipeline's runners have no fixed addresses, so the default is every address; the API still requires an IAM identity with an access entry."
  type        = list(string)
  default     = ["0.0.0.0/0"]
}

variable "deploy_role_name" {
  description = "infra/base's deploy role, which the on-demand pipeline deploys with."
  type        = string
  default     = "job-funnel-deploy"
}

variable "personal_site_origin" {
  description = "The personal site's origin, which the demonstration's APIs allow cross-origin."
  type        = string
}
