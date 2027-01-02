// The demo itself, and the alert that stops it when it runs too long. GitHub deploys this, each time, into what demo.bicep made.
//
// PostgreSQL, the Migrator and the API share one container app and keep nothing on disk that outlives it, so
// stopping when idle is also what resets the data. docs/slices/04-first-live-demo.md has the plan and the cost.

targetScope = 'resourceGroup'

@description('As in demo.bicep.')
@maxLength(27)
param slug string = 'slipway'

param registryName string

@description('The tag of the api and migrator images in the registry.')
@minLength(1)
param version string

@description('The digest of the PostgreSQL image in the registry, sha256: included. It is for one platform, so it is not the digest in PostgresImage, which covers them all.')
@minLength(71)
param postgresDigest string

@description('Running hours in any 24 after which the demo is stopped.')
@minValue(1)
@maxValue(23)
param maxHoursADay int = 6

param location string = resourceGroup().location

@description('The demo\'s own host name, such as app.demo.example.com. Empty keeps the one Azure gives it. The runbook has the DNS records that must exist first.')
param customDomainName string = ''

@description('The mail server. Empty: the demo sends no email.')
param emailHost string = ''

param emailPort int = 587

@allowed([ 'StartTls', 'Tls' ])
param emailSecurity string = 'StartTls'

param emailUserName string = ''

@secure()
param emailPassword string = ''

@description('The address it sends from, which the mail provider must know.')
param emailFrom string = ''

@description('Where answers go, if not to emailFrom.')
param emailReplyTo string = ''

@description('Who is told the address of everybody who confirms one at the demo. The app does not start without it if it sends email.')
param demoTellAddress string = ''

// New for every deployment, and never an output. Nothing has to remember them, because the database they open
// does not outlive the app's copy.
@secure()
param ownerPassword string = newGuid()

@secure()
param apiPassword string = newGuid()

@description('Whoever enters it first is the admin, until the demo next stops.')
@secure()
param setupCode string = newGuid()

@description('Signs the links that the demo emails, so that they still work after it has stopped and lost its database. A new deployment ends them.')
@secure()
param demoLinkKey string = newGuid()

var name = '${slug}-demo'
// A browser sends the name in lower case, and the API compares it exactly. Everything that holds the address is made from this.
var ownHost = toLower(customDomainName)
var host = empty(ownHost) ? '${name}.${environment.properties.defaultDomain}' : ownHost
var sendsEmail = !empty(emailHost)
var signsInToSendEmail = sendsEmail && !empty(emailPassword)
var databaseServer = 'Host=localhost;Port=5432;Database=${slug}_dev'
// The Migrator accepts only letters and digits in the API's password.
var apiLoginSecret = replace(apiPassword, '-', '')

resource registry 'Microsoft.ContainerRegistry/registries@2025-04-01' existing = {
  name: registryName
}

resource puller 'Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31' existing = {
  name: '${name}-pull'
}

resource environment 'Microsoft.App/managedEnvironments@2025-07-01' existing = {
  name: name
}

resource app 'Microsoft.App/containerApps@2025-07-01' = {
  name: name
  location: location
  identity: {
    type: 'UserAssigned'
    userAssignedIdentities: { '${puller.id}': {} }
  }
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
        // Auto: bound when the certificate below is ready, which cannot be made before the app has the name.
        customDomains: empty(ownHost) ? [] : [ { name: ownHost, bindingType: 'Auto' } ]
      }
      registries: [
        { server: registry.properties.loginServer, identity: puller.id }
      ]
      // The linter does not see that a value built from a secure parameter is one too.
      secrets: concat([
        { name: 'owner-password', value: ownerPassword }
        #disable-next-line use-secure-value-for-secure-inputs
        { name: 'api-password', value: apiLoginSecret }
        #disable-next-line use-secure-value-for-secure-inputs
        { name: 'owner-connection', value: '${databaseServer};Username=postgres;Password=${ownerPassword}' }
        #disable-next-line use-secure-value-for-secure-inputs
        { name: 'api-connection', value: '${databaseServer};Username=${slug}_api;Password=${apiLoginSecret}' }
        { name: 'setup-code', value: setupCode }
        { name: 'demo-link-key', value: demoLinkKey }
      ], signsInToSendEmail ? [
        { name: 'email-password', value: emailPassword }
      ] : [])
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
          image: '${registry.properties.loginServer}/postgres@${postgresDigest}'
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
          env: concat([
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
          ], sendsEmail ? [
            { name: 'Email__Host', value: emailHost }
            { name: 'Email__Port', value: string(emailPort) }
            { name: 'Email__Security', value: emailSecurity }
            { name: 'Email__From', value: emailFrom }
            { name: 'Email__ReplyTo', value: emailReplyTo }
            { name: 'Demo__TellAddress', value: demoTellAddress }
            { name: 'Demo__LinkKey', secretRef: 'demo-link-key' }
          ] : [], signsInToSendEmail ? [
            { name: 'Email__UserName', value: emailUserName }
            { name: 'Email__Password', secretRef: 'email-password' }
          ] : [])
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

// Free, and renewed by Azure while the name still points at the app and the app is not stopped.
resource certificate 'Microsoft.App/managedEnvironments/managedCertificates@2025-07-01' = if (!empty(ownHost)) {
  parent: environment
  name: '${name}-${uniqueString(ownHost)}' // another domain gets another certificate
  location: location
  properties: {
    subjectName: ownHost
    domainControlValidation: 'CNAME'
  }
  dependsOn: [ app ]
}

// The action group is demo.bicep's. It stops the app and sends an email.
resource stopAndTell 'Microsoft.Insights/actionGroups@2023-01-01' existing = {
  name: '${name}-stop'
}

resource runningTooLong 'Microsoft.Insights/metricAlerts@2018-03-01' = {
  name: '${name}-running-too-long'
  location: 'global'
  properties: {
    description: 'The demo ran for more than ${maxHoursADay} of the last 24 hours, so it was stopped. The runbook says how to start it.'
    severity: 2
    enabled: true
    scopes: [ app.id ]
    evaluationFrequency: 'PT5M'
    windowSize: 'P1D'
    criteria: {
      'odata.type': 'Microsoft.Azure.Monitor.SingleResourceMultipleMetricCriteria'
      allOf: [
        {
          criterionType: 'StaticThresholdCriterion'
          name: 'running time'
          metricName: 'Replicas'
          // Azure counts the copies twice a minute. An average would leave out the time before the app existed, and
          // read too high on its first day.
          timeAggregation: 'Total'
          operator: 'GreaterThan'
          threshold: maxHoursADay * 120
        }
      ]
    }
    actions: [ { actionGroupId: stopAndTell.id } ]
  }
}

output address string = 'https://${host}'
