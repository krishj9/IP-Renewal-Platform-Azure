{{- define "ip-platform.name" -}}
{{- default .Chart.Name .Values.nameOverride | trunc 63 | trimSuffix "-" -}}
{{- end -}}

{{- define "ip-platform.fullname" -}}
{{- printf "%s" (include "ip-platform.name" .) | trunc 63 | trimSuffix "-" -}}
{{- end -}}

{{- define "ip-platform.labels" -}}
app.kubernetes.io/name: {{ include "ip-platform.name" . }}
app.kubernetes.io/instance: {{ .Release.Name }}
app.kubernetes.io/version: {{ .Chart.AppVersion | quote }}
app.kubernetes.io/managed-by: {{ .Release.Service }}
{{- end -}}
