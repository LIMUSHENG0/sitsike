"""Configuration tests run without touching system paths or opening sockets."""
import unittest
from unittest.mock import patch

import init_example


class Configuration(unittest.TestCase):
    def test_custom_ports_and_unique_secret(self):
        # The documentation address is intentionally not routable.
        inputs = ['VPN.Example.com', '192.0.2.1', '9443', '55555']
        with patch('builtins.input', side_effect=inputs * 2), \
                patch.object(init_example.ipaddress.IPv4Address, 'is_global', True):
            cfg = init_example.settings()
            other = init_example.settings()
        node = init_example.relay_config(cfg)
        self.assertEqual(cfg['origin'], 'https://vpn.example.com:9443')
        self.assertEqual(cfg['sni'], 'vpn.example.com')
        self.assertEqual(node['listen'], ':55555')
        self.assertEqual(node['trafficStats']['secret'], cfg['stats_secret'])
        self.assertNotEqual(cfg['stats_secret'], other['stats_secret'])
        self.assertIn('reject(192.0.2.1)', node['acl']['inline'])
        self.assertEqual(node['auth']['http']['url'],
                         f"http://127.0.0.1:{cfg['auth_port']}/authenticate")

    def test_invalid_hosts_and_addresses(self):
        for inputs in ([''], ['bad/name.example'], ['-vpn.example'], ['vpn.example', ''],
                       ['vpn.example', '127.0.0.1'], ['vpn.example', '10.0.0.1'],
                       ['vpn.example', '224.0.0.1'], ['vpn.example', '192.0.2.1']):
            with self.subTest(inputs=inputs), patch('builtins.input', side_effect=inputs):
                with self.assertRaises(SystemExit):
                    init_example.settings()

    def test_invalid_ports(self):
        for port in ('443', '65536', '0', '-1', 'abc'):
            with patch('builtins.input', return_value=port), self.assertRaises(SystemExit):
                init_example.read_port('Port', 2087)


if __name__ == '__main__':
    unittest.main()
