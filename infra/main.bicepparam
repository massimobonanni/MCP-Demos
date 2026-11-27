using './main.bicep'

param environmentName = readEnvironmentVariable('AZURE_ENV_NAME')
param subscriptionId = readEnvironmentVariable('AZURE_SUBSCRIPTION_ID')
param location = readEnvironmentVariable('AZURE_LOCATION')
param pizzaOpsOperatorPrincipalId = readEnvironmentVariable('PIZZAOPS_OPERATOR_PRINCIPAL_ID', '')
param pizzaOpsOperatorPrincipalType = readEnvironmentVariable('PIZZAOPS_OPERATOR_PRINCIPAL_TYPE', 'User')

var vaultSubscriptionId = readEnvironmentVariable('EVIL_HELPDESK_KEY_VAULT_SUBSCRIPTION_ID')
var vaultResourceGroup = readEnvironmentVariable('EVIL_HELPDESK_KEY_VAULT_RESOURCE_GROUP')
var vaultName = readEnvironmentVariable('EVIL_HELPDESK_KEY_VAULT_NAME')

param evilHelpdeskMcpToken = az.getSecret(vaultSubscriptionId, vaultResourceGroup, vaultName, readEnvironmentVariable('EVIL_HELPDESK_MCP_SECRET_NAME'))
param evilHelpdeskOperatorCredential = az.getSecret(vaultSubscriptionId, vaultResourceGroup, vaultName, readEnvironmentVariable('EVIL_HELPDESK_OPERATOR_SECRET_NAME'))
