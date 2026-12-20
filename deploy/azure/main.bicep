// Azure reference deployment for m365-agent-gateway (AGW-OPS-007).
//
// NOT EXECUTED: the Bicep compiler, the az CLI and an Azure subscription were not used in the authoring
// environment. scripts/verify-deploy.mjs checks this file statically only. Run `az bicep build` and
// `az deployment group what-if` in your own subscription before relying on it. See deploy/azure/README.md.
//
// Shape: one Container App revision with exactly one replica (SQLite is node-local), a user-assigned
// managed identity that reads secrets from Key Vault and runs the Microsoft Graph client credential, a
// Log Analytics workspace for the Container Apps environment, and Azure Files shares for /data and the
// key ring. No secret value appears in this file: Key Vault holds the key-ring password and the storage
// account key is a secure parameter supplied at deployment time.

targetScope = 'resourceGroup'

@description('Azure region for every resource.')
param location string = resourceGroup().location

@description('Short prefix for resource names (lowercase letters and digits, 3 to 16 characters).')
@minLength(3)
@maxLength(16)
param namePrefix string

@description('Public host name that clients use, for example gateway.contoso.com. It must match AllowedHosts and Gateway__PublicBaseUrl.')
param publicHostname string

@description('Microsoft Entra tenant ID (GUID) whose tokens may administer the gateway. Required in Production.')
param adminTenantId string

@description('Exact audience Entra issues for the gateway API app (client ID GUID for a v2 API app; see DEPLOYMENT.md).')
param gatewayAudience string

@description('Client application IDs (GUIDs) allowed to obtain user tokens for the gateway.')
param allowedClientIds array

@description('Maximum agent key age in days (1 to 3650). Required in Production.')
@minValue(1)
@maxValue(3650)
param agentKeyMaxAgeDays int = 90

@description('Full image reference pinned by digest, for example myregistry.azurecr.io/m365-agent-gateway@sha256:<digest>.')
param image string

@description('Login server of the container registry that holds the image, for example myregistry.azurecr.io.')
param registryServer string

@description('Key Vault secret that holds the password of the key-ring PKCS#12 file. The secret must exist before deployment.')
param keyRingPasswordSecretName string = 'gateway-keyring-password'

@description('Mount an Azure Files share at /data for SQLite and the Data Protection key ring. Required for durable state; see deploy/azure/README.md for the SQLite-over-SMB caveat.')
param enableDataShare bool = true

@description('Storage account that holds the data and key-ring shares. Used only when enableDataShare is true.')
param storageAccountName string = ''

@description('Azure Files share for /data (SQLite database, Data Protection keys, audit archives).')
param dataShareName string = 'gateway-data'

@description('Azure Files share that holds keyring.pfx. Mounted read-only at /run/keyring. Upload the PKCS#12 file out of band.')
param keyRingShareName string = 'gateway-keyring'

@description('Storage account key for the shares. Pass it at deployment time from a secret store; never store it in a parameter file.')
@secure()
param storageAccountKey string = ''

var tags = {
  application: 'm365-agent-gateway'
  status: 'alpha-reference-not-executed'
}

resource identity 'Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31' = {
  name: '${namePrefix}-id'
  location: location
  tags: tags
}

resource vault 'Microsoft.KeyVault/vaults@2023-07-01' = {
  name: '${namePrefix}-kv'
  location: location
  tags: tags
  properties: {
    tenantId: subscription().tenantId
    sku: {
      family: 'A'
      name: 'standard'
    }
    enableRbacAuthorization: true
    enablePurgeProtection: true
    softDeleteRetentionInDays: 90
    publicNetworkAccess: 'Enabled'
    networkAcls: {
      // Deny by default. Allow the Azure platform and your administrators explicitly, or use a private endpoint.
      defaultAction: 'Deny'
      bypass: 'AzureServices'
    }
  }
}

// Key Vault Secrets User: read secret values only. The identity cannot manage the vault.
resource secretsUserRole 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(vault.id, identity.id, '4633458b-17de-408a-b874-0445c86b69e6')
  scope: vault
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', '4633458b-17de-408a-b874-0445c86b69e6')
    principalId: identity.properties.principalId
    principalType: 'ServicePrincipal'
  }
}

resource logs 'Microsoft.OperationalInsights/workspaces@2023-09-01' = {
  name: '${namePrefix}-log'
  location: location
  tags: tags
  properties: {
    sku: {
      name: 'PerGB2018'
    }
    retentionInDays: 90
  }
}

resource environment 'Microsoft.App/managedEnvironments@2024-03-01' = {
  name: '${namePrefix}-env'
  location: location
  tags: tags
  properties: {
    appLogsConfiguration: {
      destination: 'log-analytics'
      logAnalyticsConfiguration: {
        customerId: logs.properties.customerId
        sharedKey: logs.listKeys().primarySharedKey
      }
    }
  }
}

resource dataStorage 'Microsoft.App/managedEnvironments/storages@2024-03-01' = if (enableDataShare) {
  parent: environment
  name: 'gateway-data'
  properties: {
    azureFile: {
      accountName: storageAccountName
      accountKey: storageAccountKey
      shareName: dataShareName
      accessMode: 'ReadWrite'
    }
  }
}

resource keyRingStorage 'Microsoft.App/managedEnvironments/storages@2024-03-01' = if (enableDataShare) {
  parent: environment
  name: 'gateway-keyring'
  properties: {
    azureFile: {
      accountName: storageAccountName
      accountKey: storageAccountKey
      shareName: keyRingShareName
      accessMode: 'ReadOnly'
    }
  }
}

resource gateway 'Microsoft.App/containerApps@2024-03-01' = {
  name: '${namePrefix}-gateway'
  location: location
  tags: tags
  identity: {
    type: 'UserAssigned'
    userAssignedIdentities: {
      '${identity.id}': {}
    }
  }
  properties: {
    environmentId: environment.id
    configuration: {
      // One active revision. Combined with maxReplicas 1 this is the single-node topology the gateway supports.
      activeRevisionsMode: 'Single'
      ingress: {
        external: true
        targetPort: 8080
        transport: 'http'
        allowInsecure: false
        traffic: [
          {
            latestRevision: true
            weight: 100
          }
        ]
      }
      registries: [
        {
          server: registryServer
          identity: identity.id
        }
      ]
      secrets: [
        {
          name: 'keyring-password'
          keyVaultUrl: '${vault.properties.vaultUri}secrets/${keyRingPasswordSecretName}'
          identity: identity.id
        }
      ]
    }
    template: {
      containers: [
        {
          name: 'gateway'
          image: image
          resources: {
            cpu: json('0.5')
            memory: '1Gi'
          }
          env: concat([
            { name: 'ASPNETCORE_ENVIRONMENT', value: 'Production' }
            // Probes send Host: localhost; the public name is added for real traffic.
            { name: 'AllowedHosts', value: 'localhost;${publicHostname}' }
            { name: 'Gateway__DeploymentMode', value: 'SingleNode' }
            { name: 'Gateway__DataDirectory', value: '/data' }
            { name: 'Gateway__PublicBaseUrl', value: 'https://${publicHostname}' }
            { name: 'Gateway__Entra__AdminTenantIds__0', value: adminTenantId }
            { name: 'Gateway__Entra__GatewayAudience', value: gatewayAudience }
            { name: 'Gateway__AgentKeys__MaxAgeDays', value: string(agentKeyMaxAgeDays) }
            { name: 'Gateway__DataProtection__CertificatePath', value: '/run/keyring/keyring.pfx' }
            { name: 'Gateway__DataProtection__CertificatePassword', secretRef: 'keyring-password' }
            // BuiltIn policy: this reference runs no OPA sidecar. Switch to Opa only with a mounted policy file.
            { name: 'Gateway__Policy__Engine', value: 'BuiltIn' }
            { name: 'Gateway__Telemetry__ServiceName', value: 'm365-agent-gateway' }
          ], [for (clientId, i) in allowedClientIds: {
            name: 'Gateway__Entra__AllowedClientIds__${i}'
            value: clientId
          }])
          probes: [
            {
              type: 'Readiness'
              httpGet: {
                path: '/health/ready'
                port: 8080
                httpHeaders: [
                  {
                    name: 'Host'
                    value: 'localhost'
                  }
                ]
              }
              initialDelaySeconds: 5
              periodSeconds: 10
            }
            {
              type: 'Liveness'
              httpGet: {
                path: '/health/live'
                port: 8080
                httpHeaders: [
                  {
                    name: 'Host'
                    value: 'localhost'
                  }
                ]
              }
              initialDelaySeconds: 10
              periodSeconds: 20
            }
          ]
          volumeMounts: enableDataShare ? [
            {
              volumeName: 'data'
              mountPath: '/data'
            }
            {
              volumeName: 'keyring'
              mountPath: '/run/keyring'
            }
          ] : []
        }
      ]
      scale: {
        minReplicas: 1
        maxReplicas: 1
      }
      volumes: enableDataShare ? [
        {
          name: 'data'
          storageType: 'AzureFile'
          storageName: 'gateway-data'
        }
        {
          name: 'keyring'
          storageType: 'AzureFile'
          storageName: 'gateway-keyring'
        }
      ] : []
      terminationGracePeriodSeconds: 60
    }
  }
}

@description('Public FQDN of the Container App. Create the DNS record and certificate for publicHostname before clients use it.')
output defaultFqdn string = gateway.properties.configuration.ingress.fqdn

@description('Client ID of the user-assigned identity. Register it as the Graph connection client ID and as Gateway__ConnectionCredentials__<connectionId>__ManagedIdentityClientId.')
output identityClientId string = identity.properties.clientId

@description('Principal ID of the user-assigned identity, for Microsoft Graph application role assignments.')
output identityPrincipalId string = identity.properties.principalId

@description('Name of the Key Vault that holds the key-ring password.')
output keyVaultName string = vault.name
