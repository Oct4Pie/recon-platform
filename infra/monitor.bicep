param location string
param base string
param insightsId string
param workspaceId string
param busId string
param alertEmail string

resource actions 'Microsoft.Insights/actionGroups@2023-01-01' = {
  name: '${base}-ops'
  location: 'global'
  properties: {
    groupShortName: 'reconops'
    enabled: true
    emailReceivers: [{ name: 'Operations', emailAddress: alertEmail, useCommonAlertSchema: true }]
  }
}

resource ingestionFailures 'Microsoft.Insights/scheduledQueryRules@2023-12-01' = {
  name: '${base}-ingestion-failures'
  location: location
  kind: 'LogAlert'
  properties: {
    displayName: 'Recon ingestion failed'
    description: 'A blob trigger or ingestion worker logged a failed attempt.'
    enabled: true
    severity: 2
    evaluationFrequency: 'PT5M'
    windowSize: 'PT15M'
    scopes: [workspaceId]
    criteria: {
      allOf: [
        {
          query: '''
          AppTraces
          | where SeverityLevel >= 3
          | where Message startswith "Failed to queue inbox file" or Message startswith "Failed ingestion"
          '''
          timeAggregation: 'Count'
          operator: 'GreaterThan'
          threshold: 0
          failingPeriods: { numberOfEvaluationPeriods: 1, minFailingPeriodsToAlert: 1 }
        }
      ]
    }
    actions: { actionGroups: [actions.id] }
    autoMitigate: true
    skipQueryValidation: true
  }
}

resource deadLetters 'Microsoft.Insights/metricAlerts@2018-03-01' = {
  name: '${base}-dead-letters'
  location: 'global'
  properties: {
    description: 'The ingestion queue has messages in its dead-letter subqueue.'
    enabled: true
    severity: 2
    scopes: [busId]
    evaluationFrequency: 'PT5M'
    windowSize: 'PT15M'
    criteria: {
      'odata.type': 'Microsoft.Azure.Monitor.SingleResourceMultipleMetricCriteria'
      allOf: [
        {
          name: 'IngestionDeadLetters'
          criterionType: 'StaticThresholdCriterion'
          metricNamespace: 'Microsoft.ServiceBus/namespaces'
          metricName: 'DeadletteredMessages'
          dimensions: [{ name: 'EntityName', operator: 'Include', values: ['ingestion'] }]
          timeAggregation: 'Maximum'
          operator: 'GreaterThan'
          threshold: 0
        }
      ]
    }
    actions: [{ actionGroupId: actions.id }]
    autoMitigate: true
  }
}

resource workbook 'Microsoft.Insights/workbooks@2022-04-01' = {
  name: guid(insightsId, 'recon-operations')
  location: location
  kind: 'shared'
  properties: {
    displayName: 'Reconciliation operations'
    category: 'workbook'
    sourceId: insightsId
    serializedData: replace(loadTextContent('workbook.json'), '__INSIGHTS_ID__', insightsId)
  }
}
