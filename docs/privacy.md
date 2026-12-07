# script-warden privacy policy

script-warden records script activity locally when you explicitly enable monitoring.
Monitoring is machine-wide and requires administrator approval. Installing the application
does not enable monitoring.

## Information recorded

Captured information includes script-host command lines, script contents, timestamps,
working directories, user information, process ancestry, visibility, duration, and exit codes.
Scripts and command lines can contain sensitive information, including credentials and
personal data. Review what you capture before sharing files or screenshots.

## Storage and network use

Data is stored on your machine, normally under `%LOCALAPPDATA%\script-warden` for each user.
SYSTEM-level captures use the SYSTEM account's local application-data directory. The
`SCRIPT_WARDEN_DATA` environment variable can override the storage location.

The application does not upload captured information or send telemetry to the publisher.
Its viewer communicates with a local, loopback-only web server. URLs found in scripts are
recorded, not fetched by script-warden. The scripts themselves continue to execute normally
and may have their own network activity, independently of script-warden.

Access to stored data is governed by the permissions on its storage directory. Administrative
users may be able to access other users' captures. Protect the machine and any custom storage
location appropriately. Use monitoring only where you are authorized to do so.

## Controls and retention

Use `script-warden uninstall` to stop monitoring. The viewer's settings and the `config`
command also allow pausing recording and excluding interpreters or parent processes.
Captures remain until you delete them. Use the viewer's clear-data action or
`script-warden clear --yes` to clear the data roots accessible to that invocation; clearing
SYSTEM-level data may require elevation. Removing the application through Windows does
not delete captured data, configuration, or taxonomies.

## Contact

For privacy questions, use the project's
[support page](https://github.com/asklar/script-warden/issues). Do not include private scripts,
credentials, or other sensitive data in public issues.
