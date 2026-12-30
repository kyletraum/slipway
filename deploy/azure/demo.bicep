// One hosted demo, in a resource group of its own: a private image registry, the app, and a budget.
//
// PostgreSQL, the Migrator and the API share one container app and keep nothing on disk that outlives it, so
// stopping when idle is also what resets the data. docs/slices/04-first-live-demo.md has the plan and the cost.
//
// Deploy it twice. The first time, leave `version` empty: that makes the registry. Copy the images there, then
// deploy again with their tag. The gap also gives the permission to read them time to take effect.

targetScope = 'resourceGroup'

@description('Lower-case letters and digits, as in AppNames.Slug, which a test compares it with.')
@maxLength(27) // a container app's name holds 32
param slug string = 'slipway'

@description('The tag of the api and migrator images in the registry. Empty: make the registry only.')
param version string = ''

@description('The digest of the PostgreSQL image, as in PostgresImage.Sha256.')
param postgresSha256 string = '7e32e9833a6fb1c92c32552794cb6ed569d51b445a54907d35fc112ef39684db'

@description('Where the budget sends its emails. No default: an address does not belong in a public repository.')
@minLength(3)
param alertEmail string

@description('US dollars a month. The budget sends emails, and does not stop anything.')
@minValue(1)
param monthlyBudget int = 20

@description('A budget starts on the first of a month.')
param budgetStart string = utcNow('yyyy-MM-01')

param location string = resourceGroup().location

// New for every deployment, and never an output. Nothing has to remember them, because the database they open
// does not outlive the app's copy.
@secure()
param ownerPassword string = newGuid()

@secure()
param apiPassword string = newGuid()

@description('Whoever enters it first is the admin, until the demo next stops.')
@secure()
param setupCode string = newGuid()

var name = '${slug}-demo'
var host = '${name}.${environment.properties.defaultDomain}'
var databaseServer = 'Host=localhost;Port=5432;Database=${slug}_dev'
// The Migrator accepts only letters and digits in the API's password.
var apiLoginSecret = replace(apiPassword, '-', '')
var acrPull = subscriptionResourceId('Microsoft.Authorization/roleDefinitions', '7f951dda-4ed3-4680-a7ca-43fe172d538d')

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

resource app 'Microsoft.App/containerApps@2025-07-01' = if (!empty(version)) {
  name: name
  location: location
  identity: {
    type: 'UserAssigned'
    userAssignedIdentities: { '${puller.id}': {} }
  }
  dependsOn: [ pullerReadsImages ]
  properties: {
    environmentId: environment.id
    workloadProfileName: 'Consumption'
    configuration: {
      activeRevisionsMode: 'Single'
      ingress: {
        external: true
        targetPort: 8080
        transport: 'http'
        allowInsecure: false
      }
      registries: [
        { server: registry.properties.loginServer, identity: puller.id }
      ]
      // The linter does not see that a value built from a secure parameter is one too.
      secrets: [
        { name: 'owner-password', value: ownerPassword }
        #disable-next-line use-secure-value-for-secure-inputs
        { name: 'api-password', value: apiLoginSecret }
        #disable-next-line use-secure-value-for-secure-inputs
        { name: 'owner-connection', value: '${databaseServer};Username=postgres;Password=${ownerPassword}' }
        #disable-next-line use-secure-value-for-secure-inputs
        { name: 'api-connection', value: '${databaseServer};Username=${slug}_api;Password=${apiLoginSecret}' }
        { name: 'setup-code', value: setupCode }
      ]
    }
    template: {
      scale: {
        minReplicas: 0
        // Each copy would have a database of its own. It is also what bounds the cost.
        maxReplicas: 1
      }
      // Azure starts all three at once and restarts whatever exits.
      containers: [
        {
          name: 'postgres'
          image: '${registry.properties.loginServer}/postgres@sha256:${postgresSha256}'
          resources: { cpu: json('0.25'), memory: '0.5Gi' }
          env: [
            { name: 'POSTGRES_PASSWORD', secretRef: 'owner-password' }
            // The image lets anyone on its own machine in without a password, as any user. Here the API is on
            // the same machine, so its limited login would limit nothing.
            { name: 'POSTGRES_HOST_AUTH_METHOD', value: 'scram-sha-256' }
            { name: 'POSTGRES_INITDB_ARGS', value: '--auth-host=scram-sha-256 --auth-local=scram-sha-256' }
          ]
        }
        {
          name: 'migrator'
          image: '${registry.properties.loginServer}/migrator:${version}'
          // It waits after its work, or it would be restarted to repeat it.
          command: [ 'sh', '-c', 'dotnet /app/Migrator.dll && exec sleep infinity' ]
          resources: { cpu: json('0.25'), memory: '0.5Gi' }
          env: [
            // Demo adds the sample events here, and lets visitors in at the API. Each needs it.
            { name: 'DOTNET_ENVIRONMENT', value: 'Demo' }
            { name: 'ConnectionStrings__app', secretRef: 'owner-connection' }
            { name: 'DatabaseLogins__ApiPassword', secretRef: 'api-password' }
          ]
        }
        {
          name: 'api'
          image: '${registry.properties.loginServer}/api:${version}'
          resources: { cpu: json('0.5'), memory: '1Gi' }
          env: [
            { name: 'DOTNET_ENVIRONMENT', value: 'Demo' }
            { name: 'ConnectionStrings__app', secretRef: 'api-connection' }
            { name: 'Enrollment__SetupCode', secretRef: 'setup-code' }
            { name: 'App__Instance', value: name }
            { name: 'App__EnvironmentLabel', value: 'DEMO' }
            { name: 'AllowedHosts', value: '${host};localhost' } // localhost is the probe's
            { name: 'Auth__AllowedOrigins', value: 'https://${host}' }
            { name: 'Auth__PasskeyDomain', value: host }
            // Azure's proxy is the only way in. Without this, all visitors would share one limit.
            { name: 'Proxy__Trusted', value: 'true' }
          ]
          probes: [
            {
              type: 'Startup'
              tcpSocket: { port: 8080 }
              periodSeconds: 3
              failureThreshold: 20
            }
            {
              // It reads the database, so it fails until the Migrator is done, and visitors wait instead of
              // meeting an error.
              type: 'Readiness'
              httpGet: {
                path: '/api/v1/auth/state'
                port: 8080
                httpHeaders: [ { name: 'Host', value: 'localhost' } ]
              }
              periodSeconds: 3
              timeoutSeconds: 3
              failureThreshold: 20
            }
          ]
        }
      ]
    }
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

output registryName string = registry.name
output address string = empty(version) ? '' : 'https://${host}'
