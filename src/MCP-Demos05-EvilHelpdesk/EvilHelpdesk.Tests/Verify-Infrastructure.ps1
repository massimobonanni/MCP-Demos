#Requires -Version 7.5
$ErrorActionPreference = 'Stop'
$parametersFile = Join-Path $PSScriptRoot '..\..\..\infra\main.bicepparam'
$env:AZURE_ENV_NAME = 'offline-validation'
$env:AZURE_SUBSCRIPTION_ID = '00000000-0000-0000-0000-000000000000'
$env:AZURE_LOCATION = 'italynorth'
$env:PIZZAOPS_OPERATOR_PRINCIPAL_ID = ''
$env:PIZZAOPS_OPERATOR_PRINCIPAL_TYPE = 'User'
$env:EVIL_HELPDESK_KEY_VAULT_SUBSCRIPTION_ID = '11111111-1111-1111-1111-111111111111'
$env:EVIL_HELPDESK_KEY_VAULT_RESOURCE_GROUP = 'offline-vault-group'
$env:EVIL_HELPDESK_KEY_VAULT_NAME = 'offline-vault'
$env:EVIL_HELPDESK_MCP_SECRET_NAME = 'mcp-secret'
$env:EVIL_HELPDESK_OPERATOR_SECRET_NAME = 'operator-secret'

$output = bicep build-params $parametersFile --stdout
if ($LASTEXITCODE -ne 0) {
    throw 'Offline Bicep parameter compilation failed.'
}
$result = $output | ConvertFrom-Json
$parameters = $result.parametersJson | ConvertFrom-Json
$template = $result.templateJson | ConvertFrom-Json
$vaultId = '/subscriptions/11111111-1111-1111-1111-111111111111/resourceGroups/offline-vault-group/providers/Microsoft.KeyVault/vaults/offline-vault'
foreach ($pair in @(@('evilHelpdeskMcpToken', 'mcp-secret'), @('evilHelpdeskOperatorCredential', 'operator-secret'))) {
    $name = $pair[0]
    $parameter = $parameters.parameters.$name
    if ($template.parameters.$name.type -ine 'secureString' -or
        $parameter.reference.keyVault.id -cne $vaultId -or
        $parameter.reference.secretName -cne $pair[1] -or
        $parameter.PSObject.Properties.Name -contains 'value') {
        throw "Invalid secure Key Vault reference for $name."
    }
}
Write-Host 'PASS: compiled secure parameters use ARM Key Vault references, not literal values.'
