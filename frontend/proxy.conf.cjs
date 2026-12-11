const target = process.env.API_URL || process.env.services__api__http__0 || 'http://localhost:5173';
module.exports = {
  '/api': { target, changeOrigin: true },
};
