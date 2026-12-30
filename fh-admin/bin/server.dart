import 'dart:io';

import '../server/server.dart';

Future<void> main(List<String> args) async {
  if (args.isNotEmpty) {
    stderr.writeln('Use SUPER_PASSWORD, REDIS_URL and PORT in the environment.');
    exitCode = 64;
    return;
  }
  final env = Platform.environment;
  final password = env['SUPER_PASSWORD'] ?? '';
  final port = int.tryParse(env['PORT'] ?? '8888');
  final redis = env['REDIS_URL'] ?? 'redis://127.0.0.1:6379';
  final dev = env['DEV_MODE'] == 'true';
  final validRedis = RegExp(r'^redis://127\.0\.0\.1:([0-9]{1,5})$').firstMatch(redis);
  final redisPort = int.tryParse(validRedis?.group(1) ?? '') ?? 0;
  if (password.trim().isEmpty ||
      port == null ||
      port < 1 ||
      port > 65535 ||
      (dev && port != 8888) ||
      redisPort < 1 ||
      redisPort > 65535) {
    stderr.writeln('Set SUPER_PASSWORD and use a local Redis URL '
        '(redis://127.0.0.1:6379). Development mode requires PORT=8888.');
    exitCode = 64;
    return;
  }
  await startServer(ServerConfig(
    redisUrl: redis,
    port: port,
    superPassword: password,
    devMode: dev,
    corsOrigin: dev ? 'http://localhost:3000' : null,
  ));
}
