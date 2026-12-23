// Monitoring for the API: an alert when the app starts returning server errors, and an availability test that
// calls /healthz from three US locations every five minutes, with an alert when it fails. With an email address
// the alerts also send mail; without one they still show as fired in the portal (Monitor > Alerts).
//
// The availability test is off by default: each run costs $0.0005, so three locations every five minutes is about
// $13 a month, nearly all of Doorway's Azure bill. .github/workflows/uptime.yml checks /healthz for free instead.

param location string
param suffix string
param insightsId string
param webAppId string
param url string

@description('Where alert emails go. Empty: no emails.')
param alertEmail string = ''

@description('Run the paid availability test (about $13 a month) and its alert.')
param availabilityTest bool = false

var testName = 'doorway-healthz-${suffix}'

resource actions 'Microsoft.Insights/actionGroups@2023-01-01' = if (!empty(alertEmail)) {
  name: 'doorway-alerts-${suffix}'
  location: 'global'
  properties: {
    groupShortName: 'doorway'
    enabled: true
    emailReceivers: [
      { name: 'owner', emailAddress: alertEmail, useCommonAlertSchema: true }
    ]
  }
}

var alertActions = empty(alertEmail) ? [] : [{ actionGroupId: actions.id }]

// The same check as the deploy's smoke test: the app answers and its database is reachable and migrated.
resource healthTest 'Microsoft.Insights/webtests@2022-06-15' = {
  name: testName
  location: location
  // Application Insights finds its tests by this tag.
  tags: { 'hidden-link:${insightsId}': 'Resource' }
  kind: 'standard'
  properties: {
    SyntheticMonitorId: testName
    Name: 'Doorway /healthz'
    Kind: 'standard'
    Enabled: availabilityTest
    Frequency: 300
    Timeout: 120   // F1 sleeps when idle and can take a while to wake
    RetryEnabled: true
    Locations: [
      { Id: 'us-va-ash-azr' }   // East US
      { Id: 'us-ca-sjc-azr' }   // West US
      { Id: 'us-il-ch1-azr' }   // North Central US
    ]
    Request: {
      RequestUrl: '${url}/healthz'
      HttpVerb: 'GET'
      ParseDependentRequests: false
    }
    ValidationRules: {
      ExpectedHttpStatusCode: 200
      SSLCheck: true
      SSLCertRemainingLifetimeCheck: 7
    }
  }
}

// Down: the health check fails from two of the three locations.
resource downAlert 'Microsoft.Insights/metricAlerts@2018-03-01' = {
  name: 'doorway-down-${suffix}'
  location: 'global'
  properties: {
    description: 'Doorway API /healthz fails from 2 or more test locations.'
    severity: 1
    enabled: availabilityTest
    scopes: [healthTest.id, insightsId]
    evaluationFrequency: 'PT5M'
    windowSize: 'PT15M'
    criteria: {
      'odata.type': 'Microsoft.Azure.Monitor.WebtestLocationAvailabilityCriteria'
      webTestId: healthTest.id
      componentId: insightsId
      failedLocationCount: 2
    }
    actions: alertActions
  }
}

// Errors: more than 5 server errors (HTTP 5xx) in 15 minutes.
resource errorsAlert 'Microsoft.Insights/metricAlerts@2018-03-01' = {
  name: 'doorway-5xx-${suffix}'
  location: 'global'
  properties: {
    description: 'Doorway API returned more than 5 server errors in 15 minutes.'
    severity: 2
    enabled: true
    scopes: [webAppId]
    evaluationFrequency: 'PT5M'
    windowSize: 'PT15M'
    criteria: {
      'odata.type': 'Microsoft.Azure.Monitor.SingleResourceMultipleMetricCriteria'
      allOf: [
        {
          criterionType: 'StaticThresholdCriterion'
          name: 'server-errors'
          metricNamespace: 'Microsoft.Web/sites'
          metricName: 'Http5xx'
          operator: 'GreaterThan'
          threshold: 5
          timeAggregation: 'Total'
        }
      ]
    }
    actions: alertActions
  }
}

output healthTestName string = healthTest.name
