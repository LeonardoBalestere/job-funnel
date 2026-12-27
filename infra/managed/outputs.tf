output "cluster_name" {
  description = "The cluster, for aws eks update-kubeconfig and the on-demand pipeline."
  value       = aws_eks_cluster.main.name
}

output "kubeconfig_command" {
  description = "Points kubectl at the cluster."
  value       = "aws eks update-kubeconfig --region ${var.region} --name ${aws_eks_cluster.main.name}"
}
