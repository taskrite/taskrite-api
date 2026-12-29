# TaskRite RabbitMQ Setup

RabbitMQ is optional messaging for email sending and in-app notification creation. Chat messages still use SQL Server plus SignalR directly; only mention/email/notification side effects go through messaging when enabled.

## Modes

`Messaging__Provider=Direct`: no RabbitMQ connection is created. Email and notification dispatchers deliver directly from the API process.

`Messaging__Provider=RabbitMQ`: API publishes `email.send.v1` and `notification.create.v1` messages to RabbitMQ. Hosted consumers process the queues asynchronously by calling the existing services.

## Queues

Default queue names:

- `taskrite.email.send`
- `taskrite.notification.create`
- `taskrite.email.send.dlq`
- `taskrite.notification.create.dlq`

Set `Messaging__InstancePrefix=customer-a` to create `customer-a.taskrite.email.send` style names when a RabbitMQ instance is shared.

## Environment

Do not commit real secrets. Use environment variables, Docker secrets, customer config files, or cloud secret management.

Required for RabbitMQ mode:

```text
Messaging__Provider=RabbitMQ
Messaging__RabbitMQ__HostName=rabbitmq
Messaging__RabbitMQ__Port=5672
Messaging__RabbitMQ__UserName=taskrite
Messaging__RabbitMQ__Password=<strong-password>
Messaging__RabbitMQ__VirtualHost=/
```

Direct mode only needs:

```text
Messaging__Provider=Direct
```

## Docker

`docker-compose.rabbitmq.yml` contains only the RabbitMQ service. Start it on its own or combine it with your own Compose file that runs the API:

```bash
docker compose -f docker-compose.rabbitmq.yml --profile rabbitmq up -d
```

Direct mode needs no container.

RabbitMQ port `5672` is not published, so the API must run in the same Compose network, or you publish the port yourself. The management UI is bound to localhost only:

```text
127.0.0.1:15672
```

Do not expose the management UI publicly in cloud production. Use VPN, SSH tunnel, or private network access.

## Health Checks

- `/health/live`: process liveness
- `/health/ready`: includes RabbitMQ only when `Provider=RabbitMQ`. It is healthy while the connection is open and both consumers are subscribed; otherwise it names the consumers that are not.

A RabbitMQ outage makes readiness unhealthy and never stops the API process, also when the broker is down at startup. Each consumer subscribes again after 2, 4, 8, ... seconds, at most `Messaging__RabbitMQ__NetworkRecoveryIntervalSeconds` (default 10) apart.

## Storage and Limits

RabbitMQ uses the `taskrite-rabbitmq-data` Docker volume. The sample config sets:

- memory limit: `768m`
- memory watermark: `0.6`
- disk free limit: `1GB`
- consumer timeout: `1800000`

Back up the volume for persistent queue recovery. Monitor queue depth and DLQ counts.

## Failure Behavior

Consumers use durable queues, persistent messages, manual acknowledgements, publisher confirms, retry headers, and DLQs. Message bodies are not logged; logs use message id, type, queue, retry count, provider, and customer instance metadata.

An email is retried only when it was certainly not accepted: the SMTP server could not be reached, it answered with a 4xx reply, or the SMTP settings could not be read. A timeout or a connection lost during the send has an unknown outcome; such a message goes to the DLQ and is not sent again.

If RabbitMQ publish fails during chat mention side effects, the error is logged and chat message delivery is not blocked. Direct mode keeps existing synchronous behavior.
