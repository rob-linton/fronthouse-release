import 'dart:async';
import 'dart:convert';

import 'package:fh_admin/services/api_client.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:http/http.dart' as http;
import 'package:http/testing.dart';

void main() {
  test('login keeps request and response bodies out of console output', () async {
    final output = <String>[];
    final client = ApiClient(baseUrl: 'https://example.invalid');
    final session = await runZoned(
      () => http.runWithClient(
        () => client.loginSuperAdmin('test-input'),
        () => MockClient((request) async {
          expect(request.url.path, '/api/auth/login');
          expect(jsonDecode(request.body)['super_password'], 'test-input');
          return http.Response('{"session":"test-result"}', 200);
        }),
      ),
      zoneSpecification: ZoneSpecification(
        print: (_, _, _, line) => output.add(line),
      ),
    );
    expect(session['session'], 'test-result');
    expect(output.join(), isNot(contains('test-input')));
    expect(output.join(), isNot(contains('test-result')));
  });
}
