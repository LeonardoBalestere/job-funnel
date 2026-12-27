variable "name" {
  description = "Prefix for every resource name, and the name the k3s node registers under."
  type        = string
  default     = "job-funnel"
}

variable "region" {
  description = "AWS region of the permanent environment."
  type        = string
}

variable "availability_zone" {
  description = "The one availability zone the subnet, the instance and the data volume live in. The volume can only attach to instances in its own zone."
  type        = string
}

variable "vpc_cidr" {
  description = "Address range of the VPC."
  type        = string
  default     = "10.20.0.0/16"
}

variable "instance_types" {
  description = "Spot instance types the node may run on, in no particular order. All x86, because SQL Server does not run on ARM, and 8 GB, the budget validated in phase 0."
  type        = list(string)
  default     = ["m5.large", "m5a.large", "m6i.large", "m6a.large", "m7i.large", "m7a.large"]

  validation {
    condition     = length(var.instance_types) > 0
    error_message = "At least one instance type is required."
  }
}

variable "root_volume_size_gb" {
  description = "Size of the instance's root volume. It holds only the operating system; everything that must survive an interruption is on the data volume."
  type        = number
  default     = 20
}

variable "data_volume_size_gb" {
  description = "Size of the persistent data volume that holds k3s and every data store."
  type        = number
  default     = 40
}

variable "k3s_channel" {
  description = "k3s release channel installed when an instance starts, such as stable or v1.34. A minor channel keeps a replacement instance from jumping minor versions over the existing data."
  type        = string
  default     = "stable"
}

variable "ecr_credential_provider" {
  description = "Release of the Kubernetes ECR credential provider the kubelet pulls service images with, and the SHA-256 of its linux/amd64 binary, published next to it."
  type = object({
    version = string
    sha256  = string
  })
  default = {
    version = "v1.37.1"
    sha256  = "f05b9d72cfd73782e75943d746172cbad5bc89a0e42b0cd98b784565f1bfe33e"
  }
}

variable "backup_retention_days" {
  description = "How many days SQL Server's backups are kept in the backup bucket before they expire."
  type        = number
  default     = 35

  validation {
    condition     = var.backup_retention_days >= 2
    error_message = "Keep backups at least two days, so a full backup and the log backups after it always remain."
  }
}

variable "hosted_zone_name" {
  description = "Name of the existing Route 53 public hosted zone of the owner's domain, such as example.com."
  type        = string
}

variable "api_hostname" {
  description = "Fully qualified host name of the API, inside the hosted zone, such as api.example.com."
  type        = string

  validation {
    condition     = endswith(var.api_hostname, ".${var.hosted_zone_name}")
    error_message = "The API host name must be inside the hosted zone."
  }
}

variable "service_images" {
  description = "One container image, and so one ECR repository, per service process: an API or a worker."
  type        = set(string)
  default     = ["catalog-api", "catalog-worker", "funnel-api", "dashboard-api", "reminders"]
}

variable "image_retention_count" {
  description = "How many tagged images each repository keeps; older ones are expired."
  type        = number
  default     = 20
}

variable "github_repository" {
  description = "The GitHub repository, as owner/name, whose main branch may assume the deploy role. Case-sensitive, as GitHub writes it in the token."
  type        = string
  default     = "LeonardoBalestere/job-funnel"
}

# The repository has immutable OIDC subjects on (GitHub's oidc/customization/sub setting), so the
# token names the owner and the repository with their numeric IDs as well. A repository deleted and
# re-created under the same name gets a new ID and cannot assume the role.
variable "github_repository_ids" {
  description = "The numeric IDs of the owner and of the repository in github_repository, as GitHub writes them in the token's subject."
  type = object({
    owner      = number
    repository = number
  })
  default = {
    owner      = 60142335
    repository = 1460321707
  }
}

variable "personal_site_origin" {
  description = "Origin of the personal site the web app lives in (ADR 0011), such as https://example.com: the one origin the API accepts from a browser, and where sign-in returns to."
  type        = string

  validation {
    condition     = can(regex("^https://[a-z0-9.-]+(:[0-9]+)?$", var.personal_site_origin))
    error_message = "The personal site's origin is https://<host>, without a path or a trailing slash."
  }
}

variable "sign_in_callback_path" {
  description = "Path of the personal site's route the user pool returns to with the authorization code."
  type        = string
  default     = "/funnel/signed-in"

  validation {
    condition     = startswith(var.sign_in_callback_path, "/")
    error_message = "The path starts with a slash."
  }
}

variable "sign_out_path" {
  description = "Path of the personal site's route the user pool returns to after signing out."
  type        = string
  default     = "/funnel"

  validation {
    condition     = startswith(var.sign_out_path, "/")
    error_message = "The path starts with a slash."
  }
}

variable "owner_email" {
  description = "The owner's e-mail address: the user pool's one user, who receives a temporary password at creation."
  type        = string
}

variable "search_agent_callback_urls" {
  description = "Where the user pool returns the search agent's connector after the owner signs it in: Claude's callback for custom connectors."
  type        = list(string)
  default     = ["https://claude.ai/api/mcp/auth_callback"]

  validation {
    condition     = alltrue([for url in var.search_agent_callback_urls : startswith(url, "https://")])
    error_message = "Every callback is an https URL."
  }
}

variable "reminders" {
  description = <<-EOT
    The scheduled Reminders function (ADR 0012), off while null. SES needs the sender verified and,
    until the account leaves the SES sandbox, the recipient too: applying this creates both identities
    and SES emails each a verification link. image_tag is the commit whose reminders image is in the
    registry; the pipeline updates the function on later merges. The schedule is EventBridge
    Scheduler's, in schedule_timezone.
  EOT
  type = object({
    sender            = string
    recipient         = string
    image_tag         = string
    language          = optional(string, "en")
    schedule          = optional(string, "cron(0 8 * * ? *)")
    schedule_timezone = optional(string, "America/Sao_Paulo")
  })
  default = null

  validation {
    condition     = var.reminders == null || contains(["en", "pt"], try(var.reminders.language, "en"))
    error_message = "The reminders' language must be en or pt."
  }
}
