// What one hosted demo stands on, in a resource group of its own: a private image registry, the hosting environment,
// what stops the demo and deletes it, and the identity GitHub deploys as. The owner deploys this, and does so again
// to change it. app.bicep has the app itself, which GitHub deploys each time. They are apart because this file hands
// out permissions, and GitHub should not be able to. docs/runbook.md has every step.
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

@description('Where every warning goes. No default: an address does not belong in a public repository.')
@minLength(3)
param alertEmail string

@description('US dollars a month. When they are spent, the demo is stopped.')
@minValue(1)
param monthlyBudget int = 20

@description('The first of the month the budget was made. Azure refuses to change it later, so a tag on the group keeps it.')
param budgetStart string = resourceGroup().?tags.?budgetStart ?? utcNow('yyyy-MM-01')

@description('The day the whole resource group deletes itself, at midnight UTC. Deploying this again renews it.')
@minLength(10)
@maxLength(10)
param expires string = dateTimeAdd(utcNow(), 'P90D', 'yyyy-MM-dd')

param location string = resourceGroup().location

var name = '${slug}-demo'
var azure = az.environment().resourceManager
var groupUrl = '${azure}${substring(resourceGroup().id, 1)}'
var asItself = { type: 'ManagedServiceIdentity', audience: azure }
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
    roleName: 'Deploy ${resourceGroup().name}' // unique in the whole directory, and two demos may share it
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
          // The alert that stops the app is deployed with it, so there is never one without the other.
          'Microsoft.Insights/metricAlerts/read'
          'Microsoft.Insights/metricAlerts/write'
          'Microsoft.Insights/actionGroups/read'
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

// ---- Stopping. The alert in app.bicep and the budget below both call this workflow, through the action group.

resource stop 'Microsoft.Logic/workflows@2019-05-01' = {
  name: '${name}-stop'
  location: location
  identity: { type: 'SystemAssigned' }
  properties: {
    definition: {
      '$schema': 'https://schema.management.azure.com/providers/Microsoft.Logic/schemas/2016-06-01/workflowdefinition.json#'
      contentVersion: '1.0.0.0'
      triggers: {
        alert: { type: 'Request', kind: 'Http', inputs: { schema: {} } }
      }
      actions: {
        // Azure also calls when an alert clears. Stopping then would stop a demo that somebody just started again.
        Unless_all_clear: {
          type: 'If'
          expression: {
            not: { equals: [ '@triggerBody()?[\'data\']?[\'essentials\']?[\'monitorCondition\']', 'Resolved' ] }
          }
          actions: {
            Stop_the_demo: {
              type: 'Http'
              inputs: {
                method: 'POST'
                uri: '${groupUrl}/providers/Microsoft.App/containerApps/${name}/stop?api-version=2025-07-01'
                authentication: asItself
              }
              operationOptions: 'DisableAsyncPattern'
            }
          }
        }
      }
    }
  }

  resource alert 'triggers' existing = {
    name: 'alert'
  }
}

resource stopRole 'Microsoft.Authorization/roleDefinitions@2022-04-01' = {
  name: guid(resourceGroup().id, 'stop')
  properties: {
    roleName: 'Stop ${resourceGroup().name}'
    description: 'Stops the demo app, and nothing more.'
    type: 'CustomRole'
    assignableScopes: [ resourceGroup().id ]
    permissions: [ { actions: [ 'Microsoft.App/containerApps/stop/action' ] } ]
  }
}

// For the whole group, because the app does not exist when this is first deployed. The group holds no other app.
resource stopMayStop 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(resourceGroup().id, stop.id, 'stop')
  properties: {
    roleDefinitionId: stopRole.id
    principalId: stop.identity.principalId
    principalType: 'ServicePrincipal'
  }
}

resource stopAndTell 'Microsoft.Insights/actionGroups@2023-01-01' = {
  name: '${name}-stop'
  location: 'global'
  properties: {
    groupShortName: 'demo stop'
    enabled: true
    emailReceivers: [ { name: 'owner', emailAddress: alertEmail, useCommonAlertSchema: true } ]
    logicAppReceivers: [
      {
        name: 'stop'
        resourceId: stop.id
        callbackUrl: stop::alert.listCallbackUrl().value
        useCommonAlertSchema: true
      }
    ]
  }
}

// ---- Expiring. Azure runs this and not GitHub, which turns off the schedules of a repository nobody touches.

resource expiry 'Microsoft.Resources/tags@2022-09-01' = {
  name: 'default'
  properties: { tags: { expires: expires, budgetStart: budgetStart } }
}

resource expire 'Microsoft.Logic/workflows@2019-05-01' = {
  name: '${name}-expire'
  location: location
  identity: { type: 'SystemAssigned' }
  properties: {
    definition: {
      '$schema': 'https://schema.management.azure.com/providers/Microsoft.Logic/schemas/2016-06-01/workflowdefinition.json#'
      contentVersion: '1.0.0.0'
      triggers: {
        // Without a start in the past it would run at once, before it has its permission, and send a false alarm.
        daily: {
          type: 'Recurrence'
          recurrence: { frequency: 'Day', interval: 1, startTime: '2026-01-01T09:00:00Z' }
        }
      }
      actions: {
        Read_the_group: {
          type: 'Http'
          inputs: { method: 'GET', uri: '${groupUrl}?api-version=2021-04-01', authentication: asItself }
        }
        // A missing date, or one that is not a date, fails here. The run then fails, and that sends an email.
        If_expired: {
          type: 'If'
          runAfter: { Read_the_group: [ 'Succeeded' ] }
          expression: {
            lessOrEquals: [ '@ticks(body(\'Read_the_group\')[\'tags\'][\'expires\'])', '@ticks(utcNow())' ]
          }
          actions: {
            Delete_the_group: {
              type: 'Http'
              inputs: { method: 'DELETE', uri: '${groupUrl}?api-version=2021-04-01', authentication: asItself }
              operationOptions: 'DisableAsyncPattern'
            }
          }
          else: {
            actions: {
              If_soon: {
                type: 'If'
                expression: {
                  less: [
                    '@ticks(body(\'Read_the_group\')[\'tags\'][\'expires\'])'
                    '@ticks(addDays(utcNow(), 7))'
                  ]
                }
                actions: {
                  // Failing on purpose is the warning: a failed run is what sends an email.
                  Warn: {
                    type: 'Terminate'
                    inputs: {
                      runStatus: 'Failed'
                      runError: {
                        code: 'ExpiresSoon'
                        message: '@{concat(\'This demo deletes itself on \', body(\'Read_the_group\')[\'tags\'][\'expires\'], \'. The runbook says how to renew it.\')}'
                      }
                    }
                  }
                }
              }
            }
          }
        }
      }
    }
  }
}

resource expireRole 'Microsoft.Authorization/roleDefinitions@2022-04-01' = {
  name: guid(resourceGroup().id, 'expire')
  properties: {
    roleName: 'Expire ${resourceGroup().name}'
    description: 'Deletes the demo resource group, and nothing outside it.'
    type: 'CustomRole'
    assignableScopes: [ resourceGroup().id ]
    permissions: [
      {
        actions: [
          'Microsoft.Resources/subscriptions/resourceGroups/read'
          'Microsoft.Resources/subscriptions/resourceGroups/delete'
        ]
      }
    ]
  }
}

resource expireMayDelete 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(resourceGroup().id, expire.id, 'expire')
  properties: {
    roleDefinitionId: expireRole.id
    principalId: expire.identity.principalId
    principalType: 'ServicePrincipal'
  }
}

// ---- Telling. Emails only: a workflow that failed must not set off the one that stops the demo.

resource tell 'Microsoft.Insights/actionGroups@2023-01-01' = {
  name: '${name}-tell'
  location: 'global'
  properties: {
    groupShortName: 'demo tell'
    enabled: true
    emailReceivers: [ { name: 'owner', emailAddress: alertEmail, useCommonAlertSchema: true } ]
  }
}

var watched = [
  { id: stop.id, name: stop.name, means: 'The demo should have been stopped, and may still be running.' }
  { id: expire.id, name: expire.name, means: 'The demo deletes itself within a week, or its expiry is broken. The last run of the workflow says which.' }
]

resource failed 'Microsoft.Insights/metricAlerts@2018-03-01' = [for workflow in watched: {
  name: '${workflow.name}-failed'
  location: 'global'
  properties: {
    description: workflow.means
    severity: 1
    enabled: true
    scopes: [ workflow.id ]
    evaluationFrequency: 'PT15M'
    windowSize: 'PT1H'
    criteria: {
      'odata.type': 'Microsoft.Azure.Monitor.SingleResourceMultipleMetricCriteria'
      allOf: [
        {
          criterionType: 'StaticThresholdCriterion'
          name: 'failed runs'
          metricName: 'RunsFailed'
          timeAggregation: 'Total'
          operator: 'GreaterThan'
          threshold: 0
        }
      ]
    }
    actions: [ { actionGroupId: tell.id } ]
  }
}]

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
        contactGroups: [ stopAndTell.id ]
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
