# Security

Please report a vulnerability privately, by email to support@simia-llc.ai with "Transpose security" in the subject, not in a public issue. Say what you found, how to reproduce it, and which Epicor version you run.

## What Transpose promises

- A conversion gives exactly SQL's rows or refuses with a coded refusal ([docs/REFUSALS.md](docs/REFUSALS.md)). A silent wrong answer is a bug: please report one.
- Request text never becomes code: names are checked identifiers, text is written as escaped literals.
- The installed library uses no reflection, no runtime assembly loading and no direct SQL. It reaches the database through Entity Framework and the Epicor services (BAQ Designer, DynamicQuery), as the calling user.
- Nothing phones home: the library and the browser modules send no telemetry and call no service outside the Epicor installation they run in.
