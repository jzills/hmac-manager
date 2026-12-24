{{/*
Expand the name of the chart.
*/}}
{{- define "hmac-manager.name" -}}
{{- default .Chart.Name .Values.nameOverride | trunc 63 | trimSuffix "-" }}
{{- end }}

{{/*
Create a default fully qualified app name.
*/}}
{{- define "hmac-manager.fullname" -}}
{{- if .Values.fullnameOverride }}
{{- .Values.fullnameOverride | trunc 63 | trimSuffix "-" }}
{{- else }}
{{- $name := default .Chart.Name .Values.nameOverride }}
{{- if contains $name .Release.Name }}
{{- .Release.Name | trunc 63 | trimSuffix "-" }}
{{- else }}
{{- printf "%s-%s" .Release.Name $name | trunc 63 | trimSuffix "-" }}
{{- end }}
{{- end }}
{{- end }}

{{/*
Common labels.
*/}}
{{- define "hmac-manager.labels" -}}
helm.sh/chart: {{ printf "%s-%s" .Chart.Name .Chart.Version | replace "+" "_" | trunc 63 | trimSuffix "-" }}
{{ include "hmac-manager.selectorLabels" . }}
{{- if .Chart.AppVersion }}
app.kubernetes.io/version: {{ .Chart.AppVersion | quote }}
{{- end }}
app.kubernetes.io/managed-by: {{ .Release.Service }}
{{- end }}

{{/*
Selector labels.
*/}}
{{- define "hmac-manager.selectorLabels" -}}
app.kubernetes.io/name: {{ include "hmac-manager.name" . }}
app.kubernetes.io/instance: {{ .Release.Name }}
{{- end }}

{{/*
Cluster-internal address of the bundled Redis instance.
*/}}
{{- define "hmac-manager.redisAddress" -}}
{{- printf "%s-redis:6379" (include "hmac-manager.fullname" .) -}}
{{- end }}

{{/*
The request headers Istio has to forward to the verifier, as a JSON array: the HMAC headers, and
every header that a scheme in .Values.policies signs.
*/}}
{{- define "hmac-manager.forwardedHeaders" -}}
{{- $headers := list "authorization" "hmac-policy" "hmac-scheme" "hmac-nonce" "hmac-daterequested" }}
{{- range .Values.policies }}
{{- range .schemes }}
{{- range .headers }}
{{- $headers = append $headers (lower .name) }}
{{- end }}
{{- end }}
{{- end }}
{{- $headers | uniq | toJson }}
{{- end }}
