// What one hosted demo stands on, in a resource group of its own: a private image registry, the hosting environment,
// a budget, and the identity GitHub deploys as. The owner deploys this, once. app.bicep has the app itself, which
// GitHub deploys each time. They are apart because this file hands out permissions, and GitHub should not be able to.
//
//   az group create --name slipway-demo --location eastus
//   az deployment group create --resource-group slipway-demo --template-file deploy/azure/demo.bicep \
//     --parameters alertEmail=<address> githubSubject=<prefix>:environment:demo
//
// <prefix> is sub_claim_prefix in `gh api repos/<owner>/<repo>/actions/oidc/customization/sub`. The GitHub environment
// `demo` then needs three secrets: AZURE_CLIENT_ID, which is this deployment's output, AZURE_TENANT_ID and
// AZURE_SUBSCRIPTION_ID.

targetScope = 'resourceGroup'

@description('Lower-case letters and digits, as in AppNames.Slug, which a test compares it with.')
@maxLength(27) // a container app's name holds 32
param slug string = 'slipway'

@description('Whom Azure lets deploy: the subject in the tokens GitHub gives one environment of one repository.')
@minLength(10)
param githubSubject string

@description('Where the budget sends its emails. No default: an address does not belong in a public repository.')
@minLength(3)
param alertEmail string

@description('US dollars a month. The budget sends emails, and does not stop anything.')
@minValue(1)
param monthlyBudget int = 20

@description('A budget starts on the first of a month.')
param budgetStart string = utcNow('yyyy-MM-01')

param location string = resourceGroup().location

var name = '${slug}-demo'
var acrPull = subscriptionResourceId('Microsoft.Authorization/roleDefinitions', '7f951dda-4ed3-4680-a7ca-43fe172d538d')
var acrPush = subscriptionResourceId('Microsoft.Authorization/roleDefinitions', '8311e382-0749-4cb8-b61a-304f252e45ec')

resource registry 'Microsoft.ContainerRegistry/registries@2025-04-01' = {
  name: '${slug}${uniqueString(resourceGroup().id)}'
  location: location
  sku: { name: 'Basic' }
  properties: { adminUserEnabled: false }
}

// The app reads its images as this identity, so there is no registry password.
resource puller 'Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31' = {
  name: '${name}-pull'
  location: location
}

resource pullerReadsImages 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: registry
  name: guid(registry.id, puller.id, acrPull)
  properties: {
    roleDefinitionId: acrPull
    principalId: puller.properties.principalId
    principalType: 'ServicePrincipal'
  }
}

// No log destination: stored logs are billed, and could hold what visitors wrote.
resource environment 'Microsoft.App/managedEnvironments@2025-07-01' = {
  name: name
  location: location
  properties: {
    workloadProfiles: [
      { name: 'Consumption', workloadProfileType: 'Consumption' }
    ]
  }
}

// GitHub signs in as this with a short-lived token, so there is no password to store.
resource deployer 'Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31' = {
  name: '${name}-deploy'
  location: location

  resource github 'federatedIdentityCredentials' = {
    name: 'github'
    properties: {
      issuer: 'https://token.actions.githubusercontent.com'
      subject: githubSubject
      audiences: [ 'api://AzureADTokenExchange' ]
    }
  }
}

// Azure's own roles for this can also delete the app and read its secrets. This one can do neither, and cannot
// grant anything. Deleting the resource group leaves the role's definition behind, granting nothing.
resource deployRole 'Microsoft.Authorization/roleDefinitions@2022-04-01' = {
  name: guid(resourceGroup().id, 'deploy')
  properties: {
    roleName: 'Deploy ${name}'
    description: 'Deploys the demo app into its resource group, and nothing more.'
    type: 'CustomRole'
    assignableScopes: [ resourceGroup().id ]
    permissions: [
      {
        actions: [
          'Microsoft.Resources/subscriptions/resourceGroups/read'
          'Microsoft.Resources/deployments/read'
          'Microsoft.Resources/deployments/write'
          'Microsoft.Resources/deployments/validate/action'
          'Microsoft.Resources/deployments/operations/read'
          'Microsoft.Resources/deployments/operationStatuses/read'
          'Microsoft.App/containerApps/read'
          'Microsoft.App/containerApps/write'
          'Microsoft.App/managedEnvironments/read'
          'Microsoft.App/managedEnvironments/join/action'
          'Microsoft.ManagedIdentity/userAssignedIdentities/read'
          'Microsoft.ManagedIdentity/userAssignedIdentities/assign/action'
          'Microsoft.ContainerRegistry/registries/read'
        ]
      }
    ]
  }
}

resource deployerDeploys 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(resourceGroup().id, deployer.id, 'deploy')
  properties: {
    roleDefinitionId: deployRole.id
    principalId: deployer.properties.principalId
    principalType: 'ServicePrincipal'
  }
}

resource deployerPushesImages 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: registry
  name: guid(registry.id, deployer.id, acrPush)
  properties: {
    roleDefinitionId: acrPush
    principalId: deployer.properties.principalId
    principalType: 'ServicePrincipal'
  }
}

resource budget 'Microsoft.Consumption/budgets@2023-11-01' = {
  name: name
  properties: {
    category: 'Cost'
    amount: monthlyBudget
    timeGrain: 'Monthly'
    timePeriod: { startDate: budgetStart }
    notifications: {
      halfSpent: {
        enabled: true
        operator: 'GreaterThanOrEqualTo'
        thresholdType: 'Actual'
        threshold: 50
        contactEmails: [ alertEmail ]
      }
      spent: {
        enabled: true
        operator: 'GreaterThanOrEqualTo'
        thresholdType: 'Actual'
        threshold: 100
        contactEmails: [ alertEmail ]
      }
      willOverspend: {
        enabled: true
        operator: 'GreaterThanOrEqualTo'
        thresholdType: 'Forecasted'
        threshold: 100
        contactEmails: [ alertEmail ]
      }
    }
  }
}

output deployerClientId string = deployer.properties.clientId
