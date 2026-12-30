# FrontHouse honeypot

The [.NET 8 service](Program.cs) collects request records and sends them to Kinesis. The [processor](../FrontHouseProcessor/Program.cs) consumes records from the stream. This service is separate from the [local proxy demonstration](../README.md#reproduce-a-failure-on-loopback).

Keep this listener isolated. Use synthetic requests and a dedicated test stream. Review exactly which request fields are captured before enabling any external service. Never route personal data, credentials or production traffic through a test listener.

## License

First-party FrontHouse code by Rob Linton is available under the [MIT licence](../LICENSE).
